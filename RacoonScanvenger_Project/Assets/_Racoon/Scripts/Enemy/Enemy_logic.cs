using System.Collections;
using UnityEngine;
using UnityEngine.AI;
using Unity.Netcode;
using Racoon.Player;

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

    [Header("STUN")]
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

    // =========================================================
    // ESTADO
    // =========================================================

    int currentPoint;

    bool chasing;
    bool waitingAtPoint;
    bool stunned;

    float lastStunTime = -Mathf.Infinity;

    // Solo lectura (lo usa la IA del singleplayer, PlayerAIBrain). Valores del servidor.
    public bool IsChasing => chasing;
    /// <summary>Acaba de pillar a alguien y está quieto: no persigue a nadie.</summary>
    public bool IsStunning => stunned;
    public PlayerController Target => targetPlayer;
    public float DetectionRange => detectionRange;
    public float AttackRange => attackRange;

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
            // El cliente no mueve el NavMeshAgent.
            agent.isStopped = true;
            agent.enabled = false;

            return;
        }

        Debug.Log(
            $"[{name}] ENEMY SPAWNED EN SERVIDOR"
        );

        // Comprobar puntos de patrulla.
        if (patrolPoints == null ||
            patrolPoints.Length == 0)
        {
            Debug.LogError(
                $"[{name}] NO TIENE PUNTOS DE PATRULLA",
                this
            );

            return;
        }

        // Comprobar NavMesh.
        if (!agent.isOnNavMesh)
        {
            Debug.LogError(
                $"[{name}] NO ESTÁ SOBRE EL NAVMESH",
                this
            );

            return;
        }

        currentPoint = 0;

        GoToCurrentPoint();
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

        // =====================================================
        // BUSCAR JUGADOR MÁS CERCANO
        // =====================================================

        FindClosestPlayer();

        // =====================================================
        // SI ESTAMOS ESPERANDO PARA VOLVER A PATRULLA
        // =====================================================

        if (returnPatrolCoroutine != null)
        {
            // Si un jugador vuelve a entrar en rango
            // durante la pausa, reanudamos persecución.
            if (targetPlayer != null)
            {
                float distanceToTarget =
                    Vector3.Distance(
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

            // Mientras esperamos no hacemos nada más.
            return;
        }

        // =====================================================
        // NO HAY PLAYER CERCA
        // =====================================================

        if (targetPlayer == null)
        {
            if (chasing)
            {
                StartReturnToPatrol();
            }
            else
            {
                PatrolMovement();
            }

            return;
        }

        // =====================================================
        // DISTANCIA AL PLAYER
        // =====================================================

        float distance = Vector3.Distance(
            transform.position,
            targetPlayer.transform.position
        );

        // =====================================================
        // PLAYER DENTRO DEL RANGO
        // =====================================================

        if (!chasing &&
            distance <= detectionRange)
        {
            StartChasing();
        }

        // =====================================================
        // PLAYER FUERA DEL RANGO
        // =====================================================

        if (chasing &&
            distance > detectionRange)
        {
            StartReturnToPatrol();

            return;
        }

        // =====================================================
        // PERSECUCIÓN
        // =====================================================

        if (chasing)
        {
            ChasePlayer(distance);

            return;
        }

        // =====================================================
        // PATRULLA
        // =====================================================

        PatrolMovement();
    }

    // =========================================================
    // PATRULLA
    // =========================================================

    void PatrolMovement()
    {
        if (stunned)
            return;

        if (chasing)
            return;

        if (returnPatrolCoroutine != null)
            return;

        if (waitingAtPoint)
            return;

        if (patrolPoints == null ||
            patrolPoints.Length == 0)
            return;

        if (!agent.enabled)
            return;

        if (!agent.isOnNavMesh)
            return;

        Transform point =
            patrolPoints[currentPoint];

        if (point == null)
        {
            NextPoint();

            return;
        }

        // Comprobar si hemos llegado.
        if (!agent.pathPending &&
            agent.remainingDistance <= pointReachDistance)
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

        // Cancelar pausa de vuelta a patrulla.
        if (returnPatrolCoroutine != null)
        {
            StopCoroutine(returnPatrolCoroutine);

            returnPatrolCoroutine = null;
        }

        if (patrolPoints == null ||
            patrolPoints.Length == 0)
            return;

        if (patrolPoints[currentPoint] == null)
            return;

        if (!agent.enabled ||
            !agent.isOnNavMesh)
            return;

        waitingAtPoint = false;

        agent.isStopped = false;
        agent.speed = patrolSpeed;
        agent.stoppingDistance = 0.1f;

        agent.SetDestination(
            patrolPoints[currentPoint].position
        );

        Debug.Log(
            $"[{name}] → PUNTO {currentPoint}"
        );
    }

    // =========================================================
    // PUNTO ALCANZADO
    // =========================================================

    void OnPointReached()
    {
        if (waitingAtPoint)
            return;

        PatrolPoint patrolPoint =
            patrolPoints[currentPoint]
                .GetComponent<PatrolPoint>();

        // -----------------------------------------------------
        // PUNTO NORMAL
        // -----------------------------------------------------

        if (patrolPoint == null ||
            !patrolPoint.isKeyPoint)
        {
            NextPoint();

            return;
        }

        // -----------------------------------------------------
        // PUNTO CLAVE
        // -----------------------------------------------------

        waitCoroutine =
            StartCoroutine(
                WaitAtKeyPoint(
                    patrolPoint.waitTime
                )
            );
    }

    // =========================================================
    // ESPERAR EN PUNTO CLAVE
    // =========================================================

    IEnumerator WaitAtKeyPoint(float waitTime)
    {
        waitingAtPoint = true;

        StopEnemy();

        Debug.Log(
            $"[{name}] PUNTO CLAVE → ESPERANDO {waitTime} SEGUNDOS"
        );

        float timer = 0f;

        while (timer < waitTime)
        {
            // Comprobar si hay un jugador cerca.
            if (targetPlayer != null &&
                !stunned)
            {
                float distance =
                    Vector3.Distance(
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
        if (!IsServer)
            return;

        currentPoint++;

        if (currentPoint >= patrolPoints.Length)
            currentPoint = 0;

        GoToCurrentPoint();
    }

    // =========================================================
    // INICIAR PERSECUCIÓN
    // =========================================================

    void StartChasing()
    {
        if (!IsServer)
            return;

        if (stunned)
            return;

        if (targetPlayer == null)
            return;

        // Cancelar espera en punto clave.
        if (waitCoroutine != null)
        {
            StopCoroutine(waitCoroutine);

            waitCoroutine = null;
        }

        // Cancelar pausa de vuelta a patrulla.
        if (returnPatrolCoroutine != null)
        {
            StopCoroutine(returnPatrolCoroutine);

            returnPatrolCoroutine = null;
        }

        chasing = true;
        waitingAtPoint = false;

        agent.isStopped = false;
        agent.speed = chaseSpeed;

        Debug.Log(
            $"[{name}] PLAYER DETECTADO → PERSIGUIENDO A {targetPlayer.name}"
        );
    }

    // =========================================================
    // INICIAR VUELTA A PATRULLA
    // =========================================================

    void StartReturnToPatrol()
    {
        if (!IsServer)
            return;

        if (stunned)
            return;

        if (returnPatrolCoroutine != null)
            return;

        chasing = false;

        returnPatrolCoroutine =
            StartCoroutine(
                ReturnToPatrolAfterDelay()
            );
    }

    // =========================================================
    // PAUSA ANTES DE VOLVER A PATRULLA
    // =========================================================

    IEnumerator ReturnToPatrolAfterDelay()
    {
        Debug.Log(
            $"[{name}] PLAYER FUERA DE RANGO → ESPERANDO {returnToPatrolDelay} SEGUNDOS"
        );

        // -----------------------------------------------------
        // PARAR ENEMIGO
        // -----------------------------------------------------

        StopEnemy();

        float timer = 0f;

        while (timer < returnToPatrolDelay)
        {
            if (stunned)
                yield break;

            // Buscar si algún jugador ha vuelto
            // a entrar dentro del rango.
            FindClosestPlayer();

            if (targetPlayer != null)
            {
                float distance =
                    Vector3.Distance(
                        transform.position,
                        targetPlayer.transform.position
                    );

                if (distance <= detectionRange)
                {
                    Debug.Log(
                        $"[{name}] PLAYER VOLVIÓ DURANTE LA PAUSA → PERSIGUIENDO"
                    );

                    returnPatrolCoroutine = null;

                    StartChasing();

                    yield break;
                }
            }

            timer += Time.deltaTime;

            yield return null;
        }

        // -----------------------------------------------------
        // FIN DE LA PAUSA
        // -----------------------------------------------------

        returnPatrolCoroutine = null;

        chasing = false;

        Debug.Log(
            $"[{name}] PAUSA TERMINADA → VUELVE A PATRULLAR"
        );

        GoToCurrentPoint();
    }

    // =========================================================
    // CANCELAR PAUSA
    // =========================================================

    void StopReturnToPatrol()
    {
        if (returnPatrolCoroutine == null)
            return;

        StopCoroutine(
            returnPatrolCoroutine
        );

        returnPatrolCoroutine = null;

        Debug.Log(
            $"[{name}] PAUSA DE VUELTA A PATRULLA CANCELADA"
        );
    }

    // =========================================================
    // PERSECUCIÓN
    // =========================================================

    void ChasePlayer(float distance)
    {
        if (!IsServer)
            return;

        if (targetPlayer == null)
            return;

        if (!agent.enabled ||
            !agent.isOnNavMesh)
            return;

        // =====================================================
        // ATAQUE
        // =====================================================

        if (distance <= attackRange)
        {
            StopEnemy();

            TryStun();

            return;
        }

        // =====================================================
        // PERSEGUIR
        // =====================================================

        agent.isStopped = false;
        agent.speed = chaseSpeed;

        agent.SetDestination(
            targetPlayer.transform.position
        );
    }

    // =========================================================
    // PARAR ENEMIGO
    // =========================================================

    void StopEnemy()
    {
        if (!agent.enabled)
            return;

        agent.isStopped = true;
        agent.velocity = Vector3.zero;
    }

    // =========================================================
    // BUSCAR PLAYER MÁS CERCANO
    // =========================================================

    void FindClosestPlayer()
    {
        if (!IsServer)
            return;

        if (NetworkManager.Singleton == null)
            return;

        PlayerController closestPlayer = null;

        float closestDistance = detectionRange;

        // Todos los jugadores spawneados (en las partidas locales los jugadores 2-4 no son PlayerObject de nadie).
        foreach (
            PlayerController player
            in FindObjectsByType<PlayerController>(FindObjectsSortMode.None))
        {
            if (player == null || !player.IsSpawned)
                continue;

            // Recién aturdida: tiene unos segundos para escapar.
            if (player == lastVictim && Time.time < lastVictimImmuneUntil)
                continue;

            float distance =
                Vector3.Distance(
                    transform.position,
                    player.transform.position
                );

            // Solo jugadores dentro del rango.
            if (distance > detectionRange)
                continue;

            // Buscar el más cercano.
            if (distance < closestDistance)
            {
                closestDistance = distance;
                closestPlayer = player;
            }
        }

        // =====================================================
        // NO HAY NINGÚN PLAYER CERCA
        // =====================================================

        if (closestPlayer == null)
        {
            targetPlayer = null;

            return;
        }

        // =====================================================
        // CAMBIÓ EL OBJETIVO
        // =====================================================

        if (targetPlayer != closestPlayer)
        {
            targetPlayer = closestPlayer;

            Debug.Log(
                $"[{name}] OBJETIVO → {closestPlayer.name}"
            );
        }
    }

    // =========================================================
    // STUN
    // =========================================================

    void TryStun()
    {
        if (!IsServer)
            return;

        if (targetPlayer == null)
            return;

        if (stunned)
            return;

        if (Time.time <
            lastStunTime + stunCooldown)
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

        stunCoroutine =
            StartCoroutine(
                StunPlayer()
            );
    }

    // =========================================================
    // STUN PLAYER
    // =========================================================

    IEnumerator StunPlayer()
    {
        PlayerController victim = targetPlayer;

        if (victim == null)
            yield break;

        stunned = true;
        chasing = false;

        // Cancelar pausa de vuelta a patrulla.
        if (returnPatrolCoroutine != null)
        {
            StopCoroutine(
                returnPatrolCoroutine
            );

            returnPatrolCoroutine = null;
        }

        StopEnemy();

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
            float distance =
                Vector3.Distance(
                    transform.position,
                    targetPlayer.transform.position
                );

            if (distance <= detectionRange)
            {
                StartChasing();

                Debug.Log(
                    $"[{name}] STUN TERMINADO → SIGUE PERSIGUIENDO"
                );
            }
            else
            {
                StartReturnToPatrol();

                Debug.Log(
                    $"[{name}] STUN TERMINADO → PAUSA → PATRULLA"
                );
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
        // Rango de detección.
        Gizmos.color = Color.yellow;

        Gizmos.DrawWireSphere(
            transform.position,
            detectionRange
        );

        // Rango de ataque.
        Gizmos.color = Color.red;

        Gizmos.DrawWireSphere(
            transform.position,
            attackRange
        );
    }
}
