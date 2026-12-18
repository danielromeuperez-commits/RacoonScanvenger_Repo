using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using Unity.Netcode;
using Racoon.Player;
using Racoon.Items;

[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(NavMeshAgent))]
public class Enemy_logic : NetworkBehaviour
{
    public enum EnemyState
    {
        IdleAtPost,
        MiniPatrol,
        Investigating,
        Chasing,
        ReturningToPost,
        Stunned
    }

    [Header("PUESTO FIJO")]
    [Tooltip("Opcional. Si se deja vacío, usará la posición inicial al spawnear.")]
    [SerializeField] Transform homePoint;
    [SerializeField] float postReachDistance = 0.6f;
    [SerializeField] float returnToPostDelay = 1.5f;
    [Tooltip("Si está activo, al volver a su puesto gira hacia la orientación de Home Point o inicial.")]
    [SerializeField] bool alignRotationAtPost = true;

    [Header("MINI-PATRULLA ALEATORIA")]
    [SerializeField] Transform[] miniPatrolPoints;
    [SerializeField] float miniPatrolSpeed = 2.2f;
    [SerializeField] float miniPatrolReachDistance = 0.6f;
    [Tooltip("Cada cuántos segundos comprueba si inicia una mini-patrulla estando en el puesto.")]
    [SerializeField, Min(0.2f)] float miniPatrolCheckInterval = 4f;
    [Tooltip("Probabilidad (0 a 1) de iniciar una mini-patrulla en cada chequeo. Mantener baja para que sea poco común.")]
    [SerializeField, Range(0f, 1f)] float miniPatrolChance = 0.15f;
    [SerializeField, Min(0f)] float miniPatrolWaitAtPoint = 1.5f;

    [Header("AVISO POR ACCIONES DEL PLAYER")]
    [Tooltip("Si está activo, escucharán cuando un player robe/recoja loot en un LootPoint.")]
    [SerializeField] bool listenToLootSteal = true;
    [Tooltip("Probabilidad (0 a 1) de generar un punto de investigación cuando un player usa un objeto.")]
    [SerializeField, Range(0f, 1f)] float itemUseAlertChance = 0.5f;
    [Tooltip("Radio máximo (en metros) alrededor de la acción para generar el punto en el suelo.")]
    [SerializeField, Min(0.5f)] float alertPointScatterRadius = 3f;
    [Tooltip("Radio máximo para buscar suelo válido en el NavMesh alrededor del punto generado.")]
    [SerializeField, Min(0.5f)] float navMeshSampleRadius = 2.5f;
    [SerializeField] float investigateSpeed = 3.2f;
    [SerializeField] float investigateReachDistance = 0.6f;
    [SerializeField, Min(0f)] float investigateWaitTime = 2.5f;

    [Header("DETECCIÓN Y ATAQUE")]
    [SerializeField] float detectionRange = 10f;
    [SerializeField] float chaseSpeed = 4.2f;
    [SerializeField] float attackRange = 1.5f;

    [Header("STUN Y LOOT")]
    [SerializeField] float stunDuration = 2f;
    [SerializeField] float stunCooldown = 1f;
    [Tooltip("Si está activo, al golpear/aturdir a un jugador suelta loot.")]
    [SerializeField] bool dropLootOnHit = true;
    [Tooltip("Fracción del loot sin vender que suelta el jugador cuando le golpea este enemigo (ej. 0.6 = 60%).")]
    [SerializeField, Range(0f, 1f)] float enemyHitDropFraction = 0.6f;

    [Header("DEBUG")]
    [SerializeField] bool debugLogs = true;

    Rigidbody rb;
    NavMeshAgent agent;

    Vector3 homePosition;
    Quaternion homeRotation;
    Vector3 investigateTarget;
    Transform activeMiniPatrolPoint;

    EnemyState currentState = EnemyState.IdleAtPost;

    PlayerController targetPlayer;
    PlayerInputHandler targetInput;
    Rigidbody targetRigidbody;
    PlayerLoot targetLoot;

    float lastStunTime = -Mathf.Infinity;
    float miniPatrolCheckTimer;

    Coroutine stateRoutine;
    Coroutine stunCoroutine;

    readonly HashSet<PlayerController> subscribedPlayers = new();

    public bool IsChasing => currentState == EnemyState.Chasing;
    public bool IsStunning => currentState == EnemyState.Stunned;
    public PlayerController Target => targetPlayer;
    public float DetectionRange => detectionRange;
    public float AttackRange => attackRange;
    public EnemyState CurrentState => currentState;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        agent = GetComponent<NavMeshAgent>();

        rb.isKinematic = true;
        rb.useGravity = false;
        rb.constraints = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;

        agent.updatePosition = true;
        agent.updateRotation = true;
        agent.stoppingDistance = 0.1f;

        CaptureHomeTransform();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (!IsServer)
        {
            agent.isStopped = true;
            agent.enabled = false;
            return;
        }

        CaptureHomeTransform();

        if (!agent.isOnNavMesh)
        {
            if (NavMesh.SamplePosition(homePosition, out NavMeshHit hit, navMeshSampleRadius, NavMesh.AllAreas))
            {
                agent.Warp(hit.position);
                homePosition = hit.position;
            }
            else
            {
                Debug.LogError($"[{name}] NO ESTÁ SOBRE EL NAVMESH", this);
                return;
            }
        }
        else if (NavMesh.SamplePosition(homePosition, out NavMeshHit homeHit, navMeshSampleRadius, NavMesh.AllAreas))
        {
            homePosition = homeHit.position;
        }

        SubscribeWorldEvents();
        EnterIdleAtPost();
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        UnsubscribeWorldEvents();
        StopStateRoutine();

        if (stunCoroutine != null)
        {
            StopCoroutine(stunCoroutine);
            stunCoroutine = null;
        }
    }

    void CaptureHomeTransform()
    {
        if (homePoint != null)
        {
            homePosition = homePoint.position;
            homeRotation = homePoint.rotation;
        }
        else
        {
            homePosition = transform.position;
            homeRotation = transform.rotation;
        }
    }

    void SubscribeWorldEvents()
    {
        LootPoint.LootGrabbed -= HandleLootGrabbed;
        LootPoint.LootGrabbed += HandleLootGrabbed;

        PlayerController.AnySpawned -= OnPlayerSpawned;
        PlayerController.AnySpawned += OnPlayerSpawned;

        for (int i = 0; i < PlayerController.All.Count; i++)
        {
            RegisterPlayerEvents(PlayerController.All[i]);
        }
    }

    void UnsubscribeWorldEvents()
    {
        LootPoint.LootGrabbed -= HandleLootGrabbed;
        PlayerController.AnySpawned -= OnPlayerSpawned;

        foreach (PlayerController player in subscribedPlayers)
        {
            if (player == null) continue;
            player.onItemUsed.RemoveListener(HandlePlayerItemUsed);
        }

        subscribedPlayers.Clear();
    }

    void OnPlayerSpawned(PlayerController player)
    {
        if (!IsServer || player == null) return;
        RegisterPlayerEvents(player);
    }

    void RegisterPlayerEvents(PlayerController player)
    {
        if (player == null || !subscribedPlayers.Add(player)) return;
        player.onItemUsed.AddListener(HandlePlayerItemUsed);
    }

    void HandleLootGrabbed(LootPoint lootPoint, PlayerController player)
    {
        if (!IsServer || !listenToLootSteal || lootPoint == null || !lootPoint.AlertEnemiesOnSteal)
            return;

        if (player != null && !player.IsTargetable)
            return;

        Vector3 origin = lootPoint.transform.position;
        float radius = lootPoint.StealAlertRadius > 0f ? lootPoint.StealAlertRadius : alertPointScatterRadius;
        ServerTriggerNoiseAt(origin, radius, lootPoint.StealAlertChance);
    }

    void HandlePlayerItemUsed(ItemData item)
    {
        if (!IsServer) return;

        Vector3 origin = targetPlayer != null ? targetPlayer.transform.position : transform.position;
        for (int i = 0; i < PlayerController.All.Count; i++)
        {
            PlayerController p = PlayerController.All[i];
            if (p != null && p.IsTargetable && p.State == PlayerState.UseItem)
            {
                origin = p.transform.position;
                break;
            }
        }

        ServerTriggerNoiseAt(origin, alertPointScatterRadius, itemUseAlertChance);
    }

    public void ServerTriggerNoiseAt(Vector3 worldOrigin, float scatterRadius, float probability)
    {
        if (!IsServer) return;
        if (currentState == EnemyState.Stunned || currentState == EnemyState.Chasing) return;
        if (probability <= 0f || Random.value > probability) return;

        if (!TrySampleGroundPoint(worldOrigin, scatterRadius, out Vector3 navPoint))
            return;

        investigateTarget = navPoint;
        StartInvestigating(navPoint);
    }

    bool TrySampleGroundPoint(Vector3 origin, float scatterRadius, out Vector3 result)
    {
        result = Vector3.zero;
        if (!agent.enabled || !agent.isOnNavMesh) return false;

        Vector2 randomCircle = Random.insideUnitCircle * scatterRadius;
        Vector3 candidate = new Vector3(origin.x + randomCircle.x, origin.y, origin.z + randomCircle.y);

        if (Physics.Raycast(candidate + Vector3.up * 2f, Vector3.down, out RaycastHit groundHit, 6f, ~0, QueryTriggerInteraction.Ignore))
        {
            candidate.y = groundHit.point.y;
        }

        if (NavMesh.SamplePosition(candidate, out NavMeshHit navHit, navMeshSampleRadius, NavMesh.AllAreas))
        {
            result = navHit.position;
            return true;
        }

        return false;
    }

    float HorizontalDistanceTo(Vector3 worldPos)
    {
        Vector3 delta = worldPos - transform.position;
        delta.y = 0f;
        return delta.magnitude;
    }

    void Update()
    {
        if (!IsServer || !agent.enabled || !agent.isOnNavMesh)
            return;

        if (currentState == EnemyState.Stunned)
            return;

        UpdateClosestTargetablePlayer();

        if (targetPlayer != null)
        {
            float distance = Vector3.Distance(transform.position, targetPlayer.transform.position);
            if (distance <= detectionRange)
            {
                if (currentState != EnemyState.Chasing)
                {
                    StartChasing();
                }

                ChasePlayer(distance);
                return;
            }
        }

        if (currentState == EnemyState.Chasing)
        {
            StartReturnToPost();
            return;
        }

        switch (currentState)
        {
            case EnemyState.IdleAtPost:
                UpdateIdleAtPost();
                break;

            case EnemyState.MiniPatrol:
                UpdateMiniPatrol();
                break;

            case EnemyState.Investigating:
                UpdateInvestigating();
                break;

            case EnemyState.ReturningToPost:
                UpdateReturningToPost();
                break;
        }
    }

    void EnterIdleAtPost()
    {
        StopStateRoutine();
        activeMiniPatrolPoint = null;
        currentState = EnemyState.IdleAtPost;
        miniPatrolCheckTimer = miniPatrolCheckInterval;

        StopAgent();

        if (alignRotationAtPost)
        {
            transform.rotation = Quaternion.Slerp(transform.rotation, homeRotation, Time.deltaTime * 8f);
        }
    }

    void UpdateIdleAtPost()
    {
        float distToHome = HorizontalDistanceTo(homePosition);
        if (distToHome > postReachDistance)
        {
            MoveAgentTo(homePosition, miniPatrolSpeed, postReachDistance);
            return;
        }

        StopAgent();

        if (alignRotationAtPost)
        {
            transform.rotation = Quaternion.RotateTowards(transform.rotation, homeRotation, 360f * Time.deltaTime);
        }

        if (miniPatrolPoints == null || miniPatrolPoints.Length == 0)
            return;

        miniPatrolCheckTimer -= Time.deltaTime;
        if (miniPatrolCheckTimer > 0f)
            return;

        miniPatrolCheckTimer = miniPatrolCheckInterval;

        float roll = Random.value;
        if (roll <= miniPatrolChance)
        {
            StartMiniPatrol();
        }
        else if (debugLogs)
        {
            Debug.Log($"[{name}] Chequeo mini-patrulla fallido ({roll:0.00} > {miniPatrolChance:0.00})", this);
        }
    }

    void StartMiniPatrol()
    {
        Transform chosen = PickRandomMiniPatrolPoint();
        if (chosen == null)
        {
            if (debugLogs)
                Debug.LogWarning($"[{name}] Mini-patrulla cancelada: no hay puntos válidos asignados.", this);
            return;
        }

        StopStateRoutine();
        activeMiniPatrolPoint = chosen;
        currentState = EnemyState.MiniPatrol;

        Vector3 dest = chosen.position;
        if (NavMesh.SamplePosition(dest, out NavMeshHit hit, navMeshSampleRadius, NavMesh.AllAreas))
        {
            dest = hit.position;
        }

        if (debugLogs)
            Debug.Log($"[{name}] → MINI-PATRULLA hacia {chosen.name}", this);

        MoveAgentTo(dest, miniPatrolSpeed, miniPatrolReachDistance);
    }

    void UpdateMiniPatrol()
    {
        if (activeMiniPatrolPoint == null)
        {
            StartReturnToPost();
            return;
        }

        bool reached = (!agent.pathPending && agent.remainingDistance <= miniPatrolReachDistance) ||
                       HorizontalDistanceTo(activeMiniPatrolPoint.position) <= miniPatrolReachDistance;

        if (reached)
        {
            StopAgent();
            stateRoutine = StartCoroutine(WaitThenReturnToPost(miniPatrolWaitAtPoint));
        }
    }

    void StartInvestigating(Vector3 destination)
    {
        StopStateRoutine();
        activeMiniPatrolPoint = null;
        currentState = EnemyState.Investigating;

        if (debugLogs)
            Debug.Log($"[{name}] → INVESTIGANDO punto en {destination}", this);

        MoveAgentTo(destination, investigateSpeed, investigateReachDistance);
    }

    void UpdateInvestigating()
    {
        bool reached = (!agent.pathPending && agent.remainingDistance <= investigateReachDistance) ||
                       HorizontalDistanceTo(investigateTarget) <= investigateReachDistance;

        if (reached)
        {
            StopAgent();
            stateRoutine = StartCoroutine(WaitThenReturnToPost(investigateWaitTime));
        }
    }

    void StartReturnToPost()
    {
        StopStateRoutine();
        activeMiniPatrolPoint = null;
        currentState = EnemyState.ReturningToPost;
        StopAgent();
        stateRoutine = StartCoroutine(ReturnToPostRoutine());
    }

    IEnumerator ReturnToPostRoutine()
    {
        if (returnToPostDelay > 0f)
        {
            yield return new WaitForSeconds(returnToPostDelay);
        }

        stateRoutine = null;

        if (currentState != EnemyState.ReturningToPost)
            yield break;

        MoveAgentTo(homePosition, miniPatrolSpeed, postReachDistance);
    }

    void UpdateReturningToPost()
    {
        if (stateRoutine != null)
            return;

        bool reached = (!agent.pathPending && agent.remainingDistance <= postReachDistance) ||
                       HorizontalDistanceTo(homePosition) <= postReachDistance;

        if (reached)
        {
            EnterIdleAtPost();
        }
    }

    IEnumerator WaitThenReturnToPost(float waitSeconds)
    {
        if (waitSeconds > 0f)
        {
            yield return new WaitForSeconds(waitSeconds);
        }

        stateRoutine = null;

        if (currentState == EnemyState.Stunned || currentState == EnemyState.Chasing)
            yield break;

        currentState = EnemyState.ReturningToPost;
        MoveAgentTo(homePosition, miniPatrolSpeed, postReachDistance);
    }

    void StartChasing()
    {
        StopStateRoutine();
        activeMiniPatrolPoint = null;
        currentState = EnemyState.Chasing;
        agent.isStopped = false;
        agent.speed = chaseSpeed;
    }

    void ChasePlayer(float distance)
    {
        if (targetPlayer == null) return;

        if (distance <= attackRange)
        {
            StopAgent();
            TryStun();
            return;
        }

        agent.isStopped = false;
        agent.speed = chaseSpeed;
        agent.SetDestination(targetPlayer.transform.position);
    }

    void UpdateClosestTargetablePlayer()
    {
        PlayerController closest = null;
        float bestDistSqr = detectionRange * detectionRange;
        Vector3 myPos = transform.position;

        IReadOnlyList<PlayerController> players = PlayerController.All;
        for (int i = 0; i < players.Count; i++)
        {
            PlayerController player = players[i];
            if (player == null || !player.IsTargetable)
                continue;

            float distSqr = (player.transform.position - myPos).sqrMagnitude;
            if (distSqr <= bestDistSqr)
            {
                bestDistSqr = distSqr;
                closest = player;
            }
        }

        if (closest == null)
        {
            targetPlayer = null;
            targetInput = null;
            targetRigidbody = null;
            targetLoot = null;
            return;
        }

        if (targetPlayer != closest)
        {
            targetPlayer = closest;
            targetInput = closest.GetComponent<PlayerInputHandler>();
            targetRigidbody = closest.GetComponent<Rigidbody>();
            targetLoot = closest.GetComponent<PlayerLoot>();
        }
    }

    Transform PickRandomMiniPatrolPoint()
    {
        if (miniPatrolPoints == null || miniPatrolPoints.Length == 0)
            return null;

        for (int attempt = 0; attempt < miniPatrolPoints.Length; attempt++)
        {
            Transform candidate = miniPatrolPoints[Random.Range(0, miniPatrolPoints.Length)];
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    void TryStun()
    {
        if (targetPlayer == null || currentState == EnemyState.Stunned)
            return;

        if (Time.time < lastStunTime + stunCooldown)
            return;

        lastStunTime = Time.time;

        if (stunCoroutine != null)
        {
            StopCoroutine(stunCoroutine);
        }

        stunCoroutine = StartCoroutine(StunPlayerRoutine());
    }

    IEnumerator StunPlayerRoutine()
    {
        if (!IsServer || targetPlayer == null)
            yield break;

        PlayerController hitPlayer = targetPlayer;
        PlayerInputHandler hitInput = targetInput;
        Rigidbody hitRigidbody = targetRigidbody;
        PlayerLoot hitLoot = targetLoot != null ? targetLoot : hitPlayer.GetComponent<PlayerLoot>();

        StopStateRoutine();
        currentState = EnemyState.Stunned;
        StopAgent();

        if (dropLootOnHit && hitLoot != null && hitPlayer != null)
        {
            Vector3 away = hitPlayer.transform.position - transform.position;
            away.y = 0f;
            if (away.sqrMagnitude < 0.0001f)
                away = -hitPlayer.transform.forward;

            hitLoot.ServerDropLoot(away.normalized, enemyHitDropFraction);
        }

        if (hitRigidbody != null && !hitRigidbody.isKinematic)
        {
            Vector3 vel = hitRigidbody.linearVelocity;
            hitRigidbody.linearVelocity = new Vector3(0f, vel.y, 0f);
            hitRigidbody.angularVelocity = Vector3.zero;
        }

        if (hitInput != null)
        {
            hitInput.SetInputEnabled(false);
        }

        yield return new WaitForSeconds(stunDuration);

        if (hitInput != null && hitPlayer != null)
        {
            hitInput.SetInputEnabled(hitPlayer.IsOwner);
        }

        stunCoroutine = null;
        currentState = EnemyState.ReturningToPost;
        MoveAgentTo(homePosition, miniPatrolSpeed, postReachDistance);
    }

    void MoveAgentTo(Vector3 destination, float speed, float stoppingDist)
    {
        if (!agent.enabled || !agent.isOnNavMesh) return;
        agent.isStopped = false;
        agent.speed = speed;
        agent.stoppingDistance = stoppingDist;
        agent.SetDestination(destination);
    }

    /// <summary>Punto del suelo en el que pisa (el pivote del guardia está a media altura).</summary>
    public Vector3 Feet => agent != null ? transform.position - Vector3.up * (agent.baseOffset * transform.lossyScale.y) : transform.position;

    // La espuma del extintor frena al guardia igual que a los jugadores (al salir, el agente vuelve a acelerar solo).
    void LateUpdate()
    {
        if (!IsServer || !agent.enabled || !agent.isOnNavMesh) return;
        float foam = FoamWall.SpeedMultiplierAt(Feet);
        if (foam < 1f) agent.velocity = Vector3.ClampMagnitude(agent.velocity, agent.speed * foam);
    }

    void StopAgent()
    {
        if (!agent.enabled || !agent.isOnNavMesh) return;
        agent.isStopped = true;
        agent.velocity = Vector3.zero;
    }

    void StopStateRoutine()
    {
        if (stateRoutine != null)
        {
            StopCoroutine(stateRoutine);
            stateRoutine = null;
        }
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, detectionRange);

        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, attackRange);

        Vector3 post = homePoint != null ? homePoint.position : homePosition;
        if (post != Vector3.zero)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawWireSphere(post, 0.35f);
        }

        if (currentState == EnemyState.Investigating)
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawSphere(investigateTarget, 0.3f);
        }
    }
}