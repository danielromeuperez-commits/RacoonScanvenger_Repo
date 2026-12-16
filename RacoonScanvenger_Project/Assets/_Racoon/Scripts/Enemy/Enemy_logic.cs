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
    [Tooltip("Segundos tras TERMINAR un aturdimiento antes de poder aturdir a nadie otra vez.")]
    [SerializeField] float stunCooldown = 1f;
    [Tooltip("Segundos tras terminar su aturdimiento en los que el enemigo ignora a esa víctima (para que pueda " +
             "escapar: sin esto, al acabar seguía pegada a él y volvía a quedar aturdida en bucle).")]
    [SerializeField, Min(0f)] float victimImmunity = 3f;

    [Header("AVISO ANTES DE ATURDIR")]
    [Tooltip("Segundos que se para y enseña un «!» antes de aturdir: da tiempo a reaccionar con un dash. 0 = al instante.")]
    [SerializeField, Min(0f)] float stunWindup = 0.4f;
    [Tooltip("Al acabar el aviso, aturde si la víctima sigue a Attack Range × esto (y sin i-frames).")]
    [SerializeField, Min(1f)] float windupRangeMultiplier = 1.3f;
    [Tooltip("SFX del aviso (lo oyen todos, sale del enemigo). Vacío = solo el «!».")]
    [SerializeField] Racoon.Feedback.SfxCue alertSfx = new();
    [SerializeField] Color alertColor = new(1f, 0.25f, 0.2f);
    [SerializeField, Min(0f)] float alertHeight = 2.2f;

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

    // Última víctima y hasta cuándo se la ignora (victimImmunity).
    PlayerController lastVictim;
    float lastVictimImmuneUntil = -Mathf.Infinity;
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

            // Recién aturdida: tiene unos segundos para escapar.
            if (player == lastVictim && Time.time < lastVictimImmuneUntil)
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

        // Esquivado con i-frames (dash, chile, derribo) o ya sin control: no lo pilla.
        if (targetPlayer.IsInvulnerable ||
            targetPlayer.IsChiliActive ||
            targetPlayer.State.IsStun())
            return;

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
        if (!IsServer)
            yield break;

        PlayerController victim = targetPlayer;
        if (victim == null)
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

        Debug.Log(
            $"[{name}] STUN → {victim.name}"
        );

        if (dropLootOnHit && hitLoot != null)
        {
            Vector3 away = hitPlayer.transform.position - transform.position;
            away.y = 0f;

            if (away.sqrMagnitude < 0.0001f)
                away = -hitPlayer.transform.forward;

            hitLoot.ServerDropLoot(away.normalized, enemyHitDropFraction);
        }

        // =====================================================
        // AVISO («!»): se para, mira a la víctima y le da un instante para escapar
        // =====================================================

        if (stunWindup > 0f)
        {
            AlertRpc(stunWindup, victim.NetworkObjectId);

            for (float t = 0f; t < stunWindup; t += Time.deltaTime)
            {
                if (victim != null)
                {
                    Vector3 look = victim.transform.position - transform.position;
                    look.y = 0f;
                    if (look.sqrMagnitude > 0.0001f)
                        transform.rotation = Quaternion.RotateTowards(transform.rotation,
                            Quaternion.LookRotation(look), 720f * Time.deltaTime);
                }
                yield return null;
            }

            bool escaped = victim == null || !victim.IsSpawned ||
                           Vector3.Distance(transform.position, victim.transform.position) >
                           attackRange * windupRangeMultiplier ||
                           victim.IsInvulnerable || victim.IsChiliActive || victim.State.IsStun();

            if (escaped)
            {
                // Se ha escapado (o lo ha esquivado con un dash): sigue persiguiendo tras el cooldown normal.
                stunned = false;
                stunCoroutine = null;
                lastStunTime = Time.time;
                FindClosestPlayer();
                if (targetPlayer != null) StartChasing();
                else StartReturnToPatrol();
                yield break;
            }
        }

        Debug.Log(
            $"[{name}] STUN → {victim.name}"
        );

        // =====================================================
        // ATURDIR AL PLAYER
        // =====================================================
        // Por el mismo camino que el resto de aturdimientos: lo aplica la máquina DUEÑA del jugador (antes se
        // tocaban su Rigidbody y su input aquí en el servidor, que en online no afectaba a los clientes), con el
        // estado HitStun replicado (animación, sin control) y sin desactivar el input, así que no choca con la
        // pausa, la cuenta atrás ni el final de partida.

        CaughtRpc(victim.NetworkObjectId);
        victim.ServerApplyItemKnock(Vector3.zero, stunDuration);

        // =====================================================
        // ESPERAR STUN
        // =====================================================

        yield return new WaitForSeconds(
            stunDuration
        );

        stunned = false;
        stunCoroutine = null;

        // La espera empieza al TERMINAR, y la víctima queda ignorada un rato para que pueda escapar.
        lastStunTime = Time.time;
        lastVictim = victim;
        lastVictimImmuneUntil = Time.time + victimImmunity;

        // =====================================================
        // COMPROBAR RANGO
        // =====================================================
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
    // AVISO «!» (todos los clientes; solo visual y sonido)
    // =========================================================

    [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
    void AlertRpc(float duration, ulong victimId)
    {
        alertSfx.Play(transform.position);
        StartCoroutine(AlertPop(duration));
        // La víctima lo nota en el mando a la vez que el «!»: sobresalto y un latido fuerte.
        PlayerController victim = FindPlayer(victimId);
        if (victim != null)
            Racoon.Feedback.Vibration.Haptics.Play(victim, Racoon.Feedback.Vibration.HapticPresets.EnemyAlert, 1f,
                Racoon.Feedback.Vibration.Haptics.PanFrom(victim.transform, transform.position));
    }

    // Todos los clientes: la víctima siente que la atrapan (el R2 se bloquea solo con el aturdimiento).
    [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
    void CaughtRpc(ulong victimId)
    {
        PlayerController victim = FindPlayer(victimId);
        if (victim != null)
            Racoon.Feedback.Vibration.Haptics.Play(victim, Racoon.Feedback.Vibration.HapticPresets.EnemyCaught, 1f,
                Racoon.Feedback.Vibration.Haptics.PanFrom(victim.transform, transform.position));
    }

    PlayerController FindPlayer(ulong id) =>
        id != ulong.MaxValue && NetworkManager != null && NetworkManager.SpawnManager != null &&
        NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out NetworkObject found)
            ? found.GetComponent<PlayerController>()
            : null;

    // =========================================================
    // MANDO (todas las máquinas): pisadas pesadas cerca y amenaza de la persecución
    // =========================================================

    // A quién persigue (lo escribe el servidor) para que cada máquina sepa si es su jugador.
    readonly NetworkVariable<ulong> chaseTargetId = new(ulong.MaxValue);
    Vector3 lastHapticPosition;
    float stepTimer;

    void LateUpdate()
    {
        if (!IsSpawned) return;

        if (IsServer)
        {
            ulong id = chasing && !stunned && targetPlayer != null ? targetPlayer.NetworkObjectId : ulong.MaxValue;
            if (chaseTargetId.Value != id) chaseTargetId.Value = id;
        }

        // Velocidad con lo que se ve (en los clientes el NavMeshAgent está apagado).
        Vector3 position = transform.position;
        Vector3 delta = position - lastHapticPosition;
        delta.y = 0f;
        lastHapticPosition = position;
        float speed = Time.deltaTime > 0f ? delta.magnitude / Time.deltaTime : 0f;

        PlayerController chased = FindPlayer(chaseTargetId.Value);
        bool chasingSomeone = chased != null;

        // Pisadas: cada vez más seguidas cuanto más rápido va; se sienten de cerca (más fuertes si persigue).
        if (speed > 0.4f && speed < 20f)
        {
            stepTimer -= Time.deltaTime;
            if (stepTimer <= 0f)
            {
                stepTimer = Mathf.Lerp(0.6f, 0.32f, Mathf.InverseLerp(patrolSpeed, chaseSpeed, speed));
                // PlayNear lo reparte a las personas de esta máquina que estén cerca (más flojo cuanto más lejos).
                Racoon.Feedback.Vibration.Haptics.PlayNear(position, Racoon.Feedback.Vibration.HapticPresets.EnemyStep,
                    detectionRange, chasingSomeone ? 1.2f : 0.8f);
            }
        }
        else stepTimer = 0f;

        // Amenaza: acelera el latido de quien es perseguido (y un poco el de quien está muy cerca).
        foreach (PlayerController player in PlayerController.LocalPlayers)
        {
            if (player == null || !player.IsLocalHuman) continue;
            float distance = Vector3.Distance(position, player.transform.position);
            float near = 1f - Mathf.Clamp01(distance / Mathf.Max(1f, detectionRange));
            float threat = player == chased ? 0.45f + 0.55f * near : 0.5f * near * near;
            if (threat > 0.05f) PlayerHaptics.SetThreat(player, threat);
        }
    }

    IEnumerator AlertPop(float duration)
    {
        var go = new GameObject("EnemyAlert");
        go.transform.SetParent(transform, false);
        go.transform.localPosition = Vector3.up * alertHeight;

        var text = go.AddComponent<TMPro.TextMeshPro>();
        text.text = "!";
        text.alignment = TMPro.TextAlignmentOptions.Center;
        text.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
        text.fontSize = 12f;
        text.fontStyle = TMPro.FontStyles.Bold;
        text.color = alertColor;
        text.outlineWidth = 0.25f;
        text.outlineColor = new Color32(30, 20, 40, 255);
        text.rectTransform.sizeDelta = new Vector2(4f, 4f);

        float total = duration + 0.15f;
        for (float t = 0f; t < total && go != null; t += Time.deltaTime)
        {
            // Pop con rebote al salir, tiembla mientras dura y se encoge al final.
            float k = Mathf.Clamp01(t / 0.12f);
            float pop = 1f + 2.2f * Mathf.Pow(k - 1f, 3f) + 1.2f * Mathf.Pow(k - 1f, 2f);
            float end = Mathf.Clamp01((total - t) / 0.1f);
            go.transform.localScale = Vector3.one * (pop * end);
            Camera cam = Camera.main;
            if (cam != null) go.transform.rotation = cam.transform.rotation;
            go.transform.localPosition = Vector3.up * alertHeight +
                                         new Vector3(Mathf.Sin(t * 70f), 0f, Mathf.Cos(t * 63f)) * 0.03f;
            yield return null;
        }

        if (go != null) Destroy(go);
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