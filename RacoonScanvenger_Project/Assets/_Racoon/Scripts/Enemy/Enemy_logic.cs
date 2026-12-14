using System.Collections;
using UnityEngine;
using UnityEngine.AI;
using Unity.Netcode;
using Racoon.Player;
using Racoon.Items;

[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(NavMeshAgent))]
public class Enemy_logic : NetworkBehaviour
{
    [Header("PATRULLA")]
    [SerializeField] Transform[] patrolPoints;
    [SerializeField] float patrolSpeed = 2f;
    [SerializeField] float pointReachDistance = 0.5f;

    [Header("PUNTOS CLAVE")]
    [SerializeField] float keyPointWaitTime = 3f;

    [Header("DETECCIÓN")]
    [SerializeField] float detectionRange = 10f;

    [Header("PERSECUCIÓN")]
    [SerializeField] float chaseSpeed = 3f;
    [SerializeField] float attackRange = 1.5f;

    [Header("VUELTA A PATRULLA")]
    [SerializeField] float returnToPatrolDelay = 1.5f;

    [Header("STUN Y LOOT")]
    [SerializeField] float stunDuration = 2f;
    [SerializeField] float stunCooldown = 1f;
    [Tooltip("Si está activo, al golpear/aturdir a un jugador suelta loot.")]
    [SerializeField] bool dropLootOnHit = true;
    [Tooltip("Fracción del loot sin vender que suelta el jugador cuando le golpea este enemigo (ej. 0.6 = 60%).")]
    [SerializeField, Range(0f, 1f)] float enemyHitDropFraction = 0.6f;

    // =========================================================
    // PROPIEDADES PÚBLICAS PARA IA / SISTEMAS EXTERNOS
    // =========================================================

    public bool IsStunning => stunned;
    public float DetectionRange => detectionRange;
    public bool IsChasing => chasing;
    public PlayerController Target => targetPlayer;
    public float AttackRange => attackRange;

    // =========================================================
    // COMPONENTES
    // =========================================================

    Rigidbody rb;
    NavMeshAgent agent;

    // =========================================================
    // PLAYER OBJETIVO
    // =========================================================

    PlayerController targetPlayer;
    PlayerInputHandler targetInput;
    Rigidbody targetRigidbody;
    PlayerLoot targetLoot;

    // =========================================================
    // ESTADO
    // =========================================================

    int currentPoint;

    bool chasing;
    bool waitingAtPoint;
    bool stunned;

    float lastStunTime = -Mathf.Infinity;

    // =========================================================
    // COROUTINES
    // =========================================================

    Coroutine waitCoroutine;
    Coroutine stunCoroutine;
    Coroutine returnPatrolCoroutine;

    // =========================================================
    // AWAKE
    // =========================================================

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        agent = GetComponent<NavMeshAgent>();

        // El NavMeshAgent controla el movimiento.
        rb.isKinematic = true;
        rb.useGravity = false;

        rb.constraints =
            RigidbodyConstraints.FreezeRotationX |
            RigidbodyConstraints.FreezeRotationZ;

        agent.updatePosition = true;
        agent.updateRotation = true;

        agent.speed = patrolSpeed;
        agent.stoppingDistance = 0.1f;
    }

    // =========================================================
    // NETWORK
    // =========================================================

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // SOLO EL SERVIDOR CONTROLA LA IA.
        if (!IsServer)
        {
            if (agent != null)
            {
                agent.isStopped = true;
                agent.enabled = false;
            }

            return;
        }

        Debug.Log($"[{name}] ENEMY SPAWNED EN SERVIDOR");

        if (patrolPoints == null || patrolPoints.Length == 0)
        {
            Debug.LogError($"[{name}] NO TIENE PUNTOS DE PATRULLA", this);
            return;
        }

        if (!agent.isOnNavMesh)
        {
            Debug.LogError($"[{name}] NO ESTÁ SOBRE EL NAVMESH", this);
            return;
        }

        currentPoint = 0;
        GoToCurrentPoint();
    }

    public override void OnNetworkDespawn()
    {
        ClearTarget();
        base.OnNetworkDespawn();
    }

    // =========================================================
    // UPDATE
    // =========================================================

    void Update()
    {
        if (!IsServer)
            return;

        if (stunned)
            return;

        FindClosestPlayer();

        if (returnPatrolCoroutine != null)
        {
            if (targetPlayer != null)
            {
                float distanceToTarget = Vector3.Distance(
                    transform.position,
                    targetPlayer.transform.position
                );

                if (distanceToTarget <= detectionRange)
                {
                    StopReturnToPatrol();
                    StartChasing();
                    return;
                }
            }

            return;
        }

        if (targetPlayer == null)
        {
            if (chasing)
                StartReturnToPatrol();
            else
                PatrolMovement();

            return;
        }

        float distance = Vector3.Distance(
            transform.position,
            targetPlayer.transform.position
        );

        if (!chasing && distance <= detectionRange)
        {
            StartChasing();
        }

        if (chasing && distance > detectionRange)
        {
            StartReturnToPatrol();
            return;
        }

        if (chasing)
        {
            ChasePlayer(distance);
            return;
        }

        PatrolMovement();
    }

    // =========================================================
    // PATRULLA
    // =========================================================

    void PatrolMovement()
    {
        if (stunned || chasing || returnPatrolCoroutine != null || waitingAtPoint)
            return;

        if (patrolPoints == null || patrolPoints.Length == 0)
            return;

        if (!CanUseAgent())
            return;

        Transform point = patrolPoints[currentPoint];
        if (point == null)
        {
            NextPoint();
            return;
        }

        if (!agent.pathPending && agent.remainingDistance <= pointReachDistance)
        {
            OnPointReached();
        }
    }

    // =========================================================
    // IR AL PUNTO ACTUAL
    // =========================================================

    void GoToCurrentPoint()
    {
        if (!IsServer)
            return;

        if (returnPatrolCoroutine != null)
        {
            StopCoroutine(returnPatrolCoroutine);
            returnPatrolCoroutine = null;
        }

        if (patrolPoints == null || patrolPoints.Length == 0)
            return;

        if (patrolPoints[currentPoint] == null)
            return;

        if (!CanUseAgent())
            return;

        waitingAtPoint = false;

        agent.isStopped = false;
        agent.speed = patrolSpeed;
        agent.stoppingDistance = 0.1f;
        agent.SetDestination(patrolPoints[currentPoint].position);

        Debug.Log($"[{name}] → PUNTO {currentPoint}");
    }

    // =========================================================
    // PUNTO ALCANZADO
    // =========================================================

    void OnPointReached()
    {
        if (waitingAtPoint)
            return;

        PatrolPoint patrolPoint = patrolPoints[currentPoint].GetComponent<PatrolPoint>();

        if (patrolPoint == null || !patrolPoint.isKeyPoint)
        {
            NextPoint();
            return;
        }

        float waitTime = patrolPoint.waitTime > 0f ? patrolPoint.waitTime : keyPointWaitTime;
        waitCoroutine = StartCoroutine(WaitAtKeyPoint(waitTime));
    }

    // =========================================================
    // ESPERAR EN PUNTO CLAVE
    // =========================================================

    IEnumerator WaitAtKeyPoint(float waitTime)
    {
        waitingAtPoint = true;
        StopEnemy();

        Debug.Log($"[{name}] PUNTO CLAVE → ESPERANDO {waitTime} SEGUNDOS");

        float timer = 0f;

        while (timer < waitTime)
        {
            if (targetPlayer != null && !stunned)
            {
                float distance = Vector3.Distance(
                    transform.position,
                    targetPlayer.transform.position
                );

                if (distance <= detectionRange)
                {
                    waitingAtPoint = false;
                    waitCoroutine = null;
                    StartChasing();
                    yield break;
                }
            }

            timer += Time.deltaTime;
            yield return null;
        }

        waitingAtPoint = false;
        waitCoroutine = null;
        NextPoint();
    }

    // =========================================================
    // SIGUIENTE PUNTO
    // =========================================================

    void NextPoint()
    {
        if (!IsServer || patrolPoints == null || patrolPoints.Length == 0)
            return;

        currentPoint = (currentPoint + 1) % patrolPoints.Length;
        GoToCurrentPoint();
    }

    // =========================================================
    // INICIAR PERSECUCIÓN
    // =========================================================

    void StartChasing()
    {
        if (!IsServer || stunned || targetPlayer == null)
            return;

        if (waitCoroutine != null)
        {
            StopCoroutine(waitCoroutine);
            waitCoroutine = null;
        }

        if (returnPatrolCoroutine != null)
        {
            StopCoroutine(returnPatrolCoroutine);
            returnPatrolCoroutine = null;
        }

        chasing = true;
        waitingAtPoint = false;

        if (CanUseAgent())
        {
            agent.isStopped = false;
            agent.speed = chaseSpeed;
        }

        Debug.Log($"[{name}] PLAYER DETECTADO → PERSIGUIENDO A {targetPlayer.name}");
    }

    // =========================================================
    // INICIAR VUELTA A PATRULLA
    // =========================================================

    void StartReturnToPatrol()
    {
        if (!IsServer || stunned || returnPatrolCoroutine != null)
            return;

        chasing = false;
        returnPatrolCoroutine = StartCoroutine(ReturnToPatrolAfterDelay());
    }

    // =========================================================
    // PAUSA ANTES DE VOLVER A PATRULLA
    // =========================================================

    IEnumerator ReturnToPatrolAfterDelay()
    {
        Debug.Log($"[{name}] PLAYER FUERA DE RANGO → ESPERANDO {returnToPatrolDelay} SEGUNDOS");

        StopEnemy();

        float timer = 0f;

        while (timer < returnToPatrolDelay)
        {
            if (stunned)
                yield break;

            FindClosestPlayer();

            if (targetPlayer != null)
            {
                float distance = Vector3.Distance(
                    transform.position,
                    targetPlayer.transform.position
                );

                if (distance <= detectionRange)
                {
                    Debug.Log($"[{name}] PLAYER VOLVIÓ DURANTE LA PAUSA → PERSIGUIENDO");
                    returnPatrolCoroutine = null;
                    StartChasing();
                    yield break;
                }
            }

            timer += Time.deltaTime;
            yield return null;
        }

        returnPatrolCoroutine = null;
        chasing = false;

        Debug.Log($"[{name}] PAUSA TERMINADA → VUELVE A PATRULLAR");
        GoToCurrentPoint();
    }

    // =========================================================
    // CANCELAR PAUSA
    // =========================================================

    void StopReturnToPatrol()
    {
        if (returnPatrolCoroutine == null)
            return;

        StopCoroutine(returnPatrolCoroutine);
        returnPatrolCoroutine = null;

        Debug.Log($"[{name}] PAUSA DE VUELTA A PATRULLA CANCELADA");
    }

    // =========================================================
    // PERSECUCIÓN
    // =========================================================

    void ChasePlayer(float distance)
    {
        if (!IsServer || targetPlayer == null || !CanUseAgent())
            return;

        if (distance <= attackRange)
        {
            StopEnemy();
            TryStun();
            return;
        }

        agent.isStopped = false;
        agent.speed = chaseSpeed;
        agent.SetDestination(targetPlayer.transform.position);
    }

    // =========================================================
    // PARAR ENEMIGO / UTILIDADES NAVMESH
    // =========================================================

    bool CanUseAgent() => agent != null && agent.enabled && agent.isOnNavMesh;

    void StopEnemy()
    {
        if (!CanUseAgent())
            return;

        agent.isStopped = true;
        agent.velocity = Vector3.zero;
    }

    void ClearTarget()
    {
        targetPlayer = null;
        targetInput = null;
        targetRigidbody = null;
        targetLoot = null;
    }

    // =========================================================
    // BUSCAR PLAYER MÁS CERCANO
    // =========================================================

    void FindClosestPlayer()
    {
        if (!IsServer || NetworkManager.Singleton == null)
            return;

        PlayerController closestPlayer = null;
        float closestDistance = detectionRange;

        foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
        {
            if (client.PlayerObject == null)
                continue;

            PlayerController player = client.PlayerObject.GetComponent<PlayerController>();
            if (player == null || !player.IsSpawned || !player.gameObject.activeInHierarchy)
                continue;

            float distance = Vector3.Distance(
                transform.position,
                player.transform.position
            );

            if (distance > detectionRange)
                continue;

            if (distance < closestDistance)
            {
                closestDistance = distance;
                closestPlayer = player;
            }
        }

        if (closestPlayer == null)
        {
            ClearTarget();
            return;
        }

        if (targetPlayer != closestPlayer)
        {
            targetPlayer = closestPlayer;
            targetInput = closestPlayer.GetComponent<PlayerInputHandler>();
            targetRigidbody = closestPlayer.GetComponent<Rigidbody>();
            targetLoot = closestPlayer.GetComponent<PlayerLoot>();

            Debug.Log($"[{name}] OBJETIVO → {closestPlayer.name}");
        }
    }

    // =========================================================
    // STUN
    // =========================================================

    void TryStun()
    {
        if (!IsServer || targetPlayer == null || stunned)
            return;

        if (Time.time < lastStunTime + stunCooldown)
            return;

        lastStunTime = Time.time;

        if (stunCoroutine != null)
        {
            StopCoroutine(stunCoroutine);
        }

        stunCoroutine = StartCoroutine(StunPlayer());
    }

    // =========================================================
    // STUN PLAYER
    // =========================================================

    IEnumerator StunPlayer()
    {
        if (!IsServer || targetPlayer == null)
            yield break;

        PlayerController hitPlayer = targetPlayer;
        PlayerInputHandler hitInput = targetInput;
        Rigidbody hitRigidbody = targetRigidbody;
        PlayerLoot hitLoot = targetLoot != null ? targetLoot : hitPlayer.GetComponent<PlayerLoot>();

        stunned = true;
        chasing = false;

        if (returnPatrolCoroutine != null)
        {
            StopCoroutine(returnPatrolCoroutine);
            returnPatrolCoroutine = null;
        }

        StopEnemy();

        Debug.Log($"[{name}] STUN → {hitPlayer.name}");

        if (dropLootOnHit && hitLoot != null)
        {
            Vector3 away = hitPlayer.transform.position - transform.position;
            away.y = 0f;

            if (away.sqrMagnitude < 0.0001f)
                away = -hitPlayer.transform.forward;

            hitLoot.ServerDropLoot(away.normalized, enemyHitDropFraction);
        }

        if (hitRigidbody != null)
        {
            Vector3 velocity = hitRigidbody.linearVelocity;
            hitRigidbody.linearVelocity = new Vector3(0f, velocity.y, 0f);
            hitRigidbody.angularVelocity = Vector3.zero;
        }

        if (hitInput != null)
        {
            hitInput.SetInputEnabled(false);
        }

        yield return new WaitForSeconds(stunDuration);

        if (hitInput != null)
        {
            hitInput.SetInputEnabled(hitPlayer != null && hitPlayer.IsOwner);
        }

        stunned = false;
        stunCoroutine = null;

        FindClosestPlayer();

        if (targetPlayer != null)
        {
            float distance = Vector3.Distance(
                transform.position,
                targetPlayer.transform.position
            );

            if (distance <= detectionRange)
            {
                StartChasing();
                Debug.Log($"[{name}] STUN TERMINADO → SIGUE PERSIGUIENDO");
            }
            else
            {
                StartReturnToPatrol();
                Debug.Log($"[{name}] STUN TERMINADO → PAUSA → PATRULLA");
            }
        }
        else
        {
            StartReturnToPatrol();
        }
    }

    // =========================================================
    // GIZMOS
    // =========================================================

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, detectionRange);

        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, attackRange);
    }
}