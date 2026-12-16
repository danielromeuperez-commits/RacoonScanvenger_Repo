using System.Collections.Generic;
using Racoon.Items;
using UnityEngine;
using UnityEngine.AI;

namespace Racoon.Player
{
    /// <summary>
    /// IA de los rivales del modo un jugador. Se añade sola a los jugadores IA (PlayerController.ConfigureLocal) y
    /// juega con los mismos botones que una persona: escribe en su PlayerInputHandler (stick, correr, mantener
    /// interactuar, golpe, objeto, cambiar objeto, dash), así que todas las reglas del juego le valen igual.
    ///
    /// Cada <see cref="thinkInterval"/> lee la partida (<see cref="ReadMatch"/>): cuántos rivales hay, qué llevan en la
    /// bolsa, sus puntos vendidos, quién va primero, el tiempo que queda, si hay guardia y dónde está, plátanos y nubes
    /// de hongo en el suelo y loot tirado. Con eso calcula su agresividad (más si va perdiendo o queda poco) y elige
    /// objetivo, por orden:
    ///   palomitas encendidas encima → pegar a alguien para pasarlas;
    ///   guardia cerca → huir;
    ///   invisible (antifaz) → acercarse al rival con más puntos vendidos y robarle;
    ///   bolsa llena / va primero / mucha gente cerca / se acaba el tiempo → vender;
    ///   loot tirado cerca → recogerlo;
    ///   rival cargado a tiro → perseguirlo y pegarle (suelta loot);
    ///   sin objeto → Item Box; si no → la estantería libre mejor puntuada (cerca, x2, sin guardia, sin gente).
    /// Mientras se mueve esquiva plátanos armados, nubes de hongo, al guardia y a quien lleve palomitas encendidas.
    /// Cada objeto tiene su momento (<see cref="ItemUrgency"/>): chile para defenderse, bebida para huir o viajes
    /// largos, tomate/plátano/hongo al rival que más vale la pena (el autoapuntado va al más cercano), palomitas solo
    /// con alguien a mano para pasarlas, antifaz con un rival rico cerca. Si el objeto bueno está en otra ranura, cambia.
    /// Tirado por un objeto, machaca Dash para levantarse. Se mueve por la NavMesh de la escena (la misma del guardia).
    /// Solo corre en el host (es quien mueve a la IA).
    /// </summary>
    [DisallowMultipleComponent]
    public class PlayerAIBrain : MonoBehaviour
    {
        enum Goal { Loot, Sell, ItemBox, Wander, Pickup, Chase, Flee, Steal }

        [Header("Decisión")]
        [Tooltip("Segundos entre decisiones (elegir objetivo, recalcular camino).")]
        [SerializeField, Min(0.05f)] float thinkInterval = 0.3f;
        [Tooltip("Va a vender cuando la bolsa llega a esta fracción (o si está llena). Baja si va primero o hay rivales cerca.")]
        [SerializeField, Range(0.2f, 1f)] float sellAtFill = 0.75f;
        [Tooltip("Con algo en la bolsa y un punto de venta a menos de esto (m), vende antes de seguir.")]
        [SerializeField, Min(0f)] float opportunisticSellDistance = 4f;
        [Tooltip("Agresividad base (0-1). Sube si va perdiendo y al final de la partida; baja si va ganando.")]
        [SerializeField, Range(0f, 1f)] float baseAggression = 0.45f;
        [Tooltip("Segundos de margen al calcular si le da tiempo a vender antes del final.")]
        [SerializeField, Min(0f)] float endgameMargin = 6f;

        [Header("Combate")]
        [Tooltip("Distancia a la que intenta golpear a un rival (m).")]
        [SerializeField, Min(0.5f)] float punchRange = 1.6f;
        [Tooltip("Probabilidad por segundo de golpear a un rival a tiro (con agresividad media).")]
        [SerializeField, Range(0f, 5f)] float punchRate = 1.2f;
        [Tooltip("Persigue a un rival con la bolsa más llena que esto (fracción) si está cerca. Baja con la agresividad.")]
        [SerializeField, Range(0f, 1f)] float chaseBagFill = 0.5f;
        [SerializeField, Min(0f)] float chaseRange = 6f;
        [Tooltip("Segundos persiguiendo (con agresividad media) antes de rendirse y volver a saquear un rato.")]
        [SerializeField, Min(1f)] float chaseGiveUp = 5f;
        [Tooltip("Objetos sin lógica propia: los usa si hay un rival a menos de esto (m).")]
        [SerializeField, Min(0f)] float itemRange = 7f;
        [Tooltip("Distancia a la que pulsa robar estando invisible (el radio real va en PF_AntifasCloak).")]
        [SerializeField, Min(0.5f)] float stealReach = 2f;

        [Header("Recoger y esquivar")]
        [Tooltip("Va a por loot tirado a menos de esto (m).")]
        [SerializeField, Min(0f)] float pickupRange = 10f;
        [Tooltip("Margen (m) por fuera del radio de detección del guardia en el que ya huye.")]
        [SerializeField, Min(0f)] float guardMargin = 1.5f;
        [Tooltip("Radio (m) en el que esquiva un plátano armado.")]
        [SerializeField, Min(0f)] float bananaAvoidRadius = 1.8f;

        [Header("Movimiento")]
        [Tooltip("Distancia a la que ya puede interactuar con el objetivo (m).")]
        [SerializeField, Min(0.3f)] float reachDistance = 1.3f;
        [Tooltip("Corre si el objetivo está más lejos que esto (m) y tiene estamina.")]
        [SerializeField, Min(0f)] float runDistance = 5f;

        PlayerController controller;
        PlayerInputHandler input;
        PlayerLoot loot;
        PlayerInventory inventory;

        NavMeshPath path;  // se crea en Awake (Unity no deja crearla en el inicializador)
        readonly List<Vector3> corners = new();
        int cornerIndex;
        bool hasNavPath;
        float sideBias = 1f;   // hacia qué lado rodea (se mantiene unos segundos para no dudar)
        float sideBiasUntil;
        static readonly RaycastHit[] whiskerHits = new RaycastHit[8];

        Goal goal;
        Component target;
        PlayerController chaseTarget;
        Vector3 targetPoint;
        float nextThink;
        float useRelease = -1f, useItemRelease = -1f;
        float nextPunchRoll, nextItemTry, nextMash, nextSwitch, nextSteal;
        float stuckTimer, wanderUntil, pressTimer;
        Vector3 lastPosition;
        float lastHitTime = -99f;
        float itemHeldSince = -1f;
        ItemData lastEquipped;
        bool fleeing;
        float chaseSince, chaseRestUntil, goalSince;
        readonly Dictionary<Component, float> unreachable = new();

        // ---------------- Lo que ve de la partida (se rellena en ReadMatch) ----------------

        int myBanked, leaderBanked, rivalCount, rivalsNear;
        PlayerController leader;           // quien más puntos vendidos tiene (puede ser él)
        float aggression;                  // 0 = prudente, 1 = a por todas
        float timeLeft = float.PositiveInfinity;
        Enemy_logic guard;
        float guardDistance = float.PositiveInfinity;
        bool guardThreat;
        PlayerController nearestRival;     // el que elegiría el autoapuntado
        float nearestRivalDistance = float.PositiveInfinity;
        SellPoint bestSell;
        float bestSellDistance = float.PositiveInfinity;

        // ---------------- Escena (compartido entre todas las IA) ----------------

        static SellPoint[] sellPoints;
        static ItemBox[] itemBoxes;
        static Enemy_logic[] guards;
        static MatchTimer matchTimer;
        static float nextSceneScan;

        static DroppedLoot[] drops = new DroppedLoot[0];
        static BananaTrap[] bananas = new BananaTrap[0];
        static MushroomCloud[] clouds = new MushroomCloud[0];
        static float nextDynamicScan;

        static readonly List<PlayerController> players = new();
        static int playersFrame = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            sellPoints = null;
            itemBoxes = null;
            guards = null;
            matchTimer = null;
            nextSceneScan = nextDynamicScan = 0f;
            drops = new DroppedLoot[0];
            bananas = new BananaTrap[0];
            clouds = new MushroomCloud[0];
            players.Clear();
            playersFrame = -1;
        }

        void Awake()
        {
            controller = GetComponent<PlayerController>();
            input = GetComponent<PlayerInputHandler>();
            loot = GetComponent<PlayerLoot>();
            inventory = GetComponent<PlayerInventory>();
            path = new NavMeshPath();
        }

        void OnEnable()
        {
            if (controller != null) controller.onHitReceived.AddListener(OnHitReceived);
        }

        void OnDisable()
        {
            if (controller != null) controller.onHitReceived.RemoveListener(OnHitReceived);
        }

        void OnHitReceived(PlayerController attacker) => lastHitTime = Time.time;

        void Update()
        {
            if (controller == null || input == null || !controller.IsSpawned || !controller.IsServer || !input.IsAI) return;

            if (!input.IsInputEnabled)
            {
                corners.Clear();
                return;
            }

            ReleaseButtons();
            TrackHeldItem();

            // Tirado por un objeto: a machacar Dash.
            if (controller.IsItemRecoveryRequired)
            {
                input.SetAIState(Vector2.zero, false, false);
                if (Time.time >= nextMash)
                {
                    nextMash = Time.time + Random.Range(0.08f, 0.16f);
                    input.AIPressDash();
                }
                return;
            }

            if (Time.time >= nextThink)
            {
                nextThink = Time.time + thinkInterval * Random.Range(0.8f, 1.2f);
                ReadMatch();
                Think();
            }

            Fight();
            UseItems();
            Steer();
        }

        // ---------------- Leer la partida ----------------

        void ReadMatch()
        {
            ScanScene();
            Vector3 position = transform.position;

            // Marcador: puntos vendidos de cada uno y quién va primero.
            myBanked = loot != null ? loot.BankedPoints : 0;
            leaderBanked = 0;
            leader = null;
            rivalCount = 0;
            rivalsNear = 0;
            nearestRival = null;
            nearestRivalDistance = float.PositiveInfinity;
            int topBanked = myBanked;
            if (myBanked > 0) leader = controller;

            foreach (PlayerController other in Players())
            {
                if (other == controller || !other.IsSpawned) continue;
                rivalCount++;
                int banked = other.TryGetComponent(out PlayerLoot l) ? l.BankedPoints : 0;
                leaderBanked = Mathf.Max(leaderBanked, banked);
                if (banked > topBanked)
                {
                    topBanked = banked;
                    leader = other;
                }

                if (!CanSee(other)) continue;
                float distance = Flat(other.transform.position - position).magnitude;
                if (distance < nearestRivalDistance)
                {
                    nearestRivalDistance = distance;
                    nearestRival = other;
                }
                if (distance < 6f && !other.State.IsGrounded()) rivalsNear++;
            }

            // Tiempo de partida.
            timeLeft = matchTimer != null && matchTimer.IsSpawned && matchTimer.IsRunning
                ? matchTimer.TimeRemaining
                : float.PositiveInfinity;

            // Agresividad: perdiendo arriesga, ganando juega a lo seguro; al final, quien va detrás va a por todas.
            int gap = leaderBanked - myBanked;   // > 0: va por detrás del mejor rival
            float scale = Mathf.Max(150f, (myBanked + leaderBanked) * 0.5f);
            aggression = Mathf.Clamp01(baseAggression + gap / scale * 0.5f);
            if (timeLeft < 45f && gap > 0) aggression = Mathf.Max(aggression, 0.8f);

            // Guardia (puede no haber).
            guard = NearestGuard(position, out guardDistance);
            guardThreat = false;
            if (guard != null && !guard.IsStunning)
            {
                float alarm = guard.DetectionRange + guardMargin + (fleeing ? 2f : 0f);
                guardThreat = (guard.IsChasing && guard.Target == controller) || guardDistance < alarm;
                // Persigue a otro que tiene más cerca que a él: lo deja estar.
                if (guardThreat && guard.IsChasing && guard.Target != null && guard.Target != controller &&
                    guardDistance > Vector3.Distance(guard.transform.position, guard.Target.transform.position) + 2f)
                    guardThreat = false;
            }

            bestSell = BestSellPoint(position, out bestSellDistance);
        }

        // ---------------- Decidir ----------------

        void Think()
        {
            chaseTarget = null;
            Vector3 position = transform.position;
            int pending = loot != null ? loot.PendingPoints : 0;
            bool bagFull = loot != null && loot.IsBagFull;
            float fill = loot != null ? loot.BagFillNormalized : 0f;

            // Palomitas encendidas encima: hay que pegar a alguien antes de que exploten.
            if (PopcornBomb.IsArmedOn(controller))
            {
                PlayerController victim = BestRival(30f, r => Punchable(r), r => 1f);
                if (victim != null)
                {
                    Chase(victim, Goal.Chase);
                    return;
                }
            }

            // Guardia cerca: huir (si no está ya a punto de acabar de vender o saquear).
            fleeing = guardThreat && !BusyAndSafe();
            if (fleeing)
            {
                SetGoal(Goal.Flee, null, FleePoint(position, guard.transform.position));
                return;
            }

            // Invisible con el antifaz: a robar al rival con más puntos vendidos que tenga a mano.
            if (AntifasCloak.IsCloaked(controller))
            {
                PlayerController mark = BestRival(14f, r => r.TryGetComponent(out PlayerLoot l) && l.BankedPoints > 0,
                    r => r.GetComponent<PlayerLoot>().BankedPoints);
                if (mark != null)
                {
                    Chase(mark, Goal.Steal);
                    return;
                }
            }

            if (Time.time < wanderUntil)
            {
                SetGoal(Goal.Wander, null, targetPoint);
                return;
            }

            if (WantsToSell(pending, fill, bagFull) && bestSell != null)
            {
                SetGoal(Goal.Sell, bestSell, ClosestPoint(bestSell, position));
                return;
            }

            // Loot tirado cerca: puntos gratis.
            if (!bagFull)
            {
                DroppedLoot drop = BestDrop(position);
                if (drop != null)
                {
                    SetGoal(Goal.Pickup, drop, drop.transform.position);
                    return;
                }
            }

            // Un rival cargado y cerca: a por él (los golpes le hacen soltar loot). Más dispuesto cuanto más agresivo.
            float chaseFill = Mathf.Lerp(chaseBagFill * 1.4f, chaseBagFill * 0.5f, aggression);
            float range = chaseRange * Mathf.Lerp(0.7f, 1.6f, aggression);
            bool riskyToChase = fill >= 0.5f && aggression < 0.6f;
            // Lleva un rato persiguiendo (a quien sea): se rinde y vuelve a lo suyo unos segundos.
            if (goal == Goal.Chase && Time.time - chaseSince > chaseGiveUp * Mathf.Lerp(0.7f, 1.4f, aggression))
                chaseRestUntil = Time.time + chaseGiveUp * Mathf.Lerp(2f, 0.8f, aggression);
            if (!bagFull && !riskyToChase && Time.time >= chaseRestUntil)
            {
                PlayerController rich = BestRival(range,
                    r => Punchable(r) && r.TryGetComponent(out PlayerLoot l) && l.BagFillNormalized >= chaseFill && !PopcornBomb.IsArmedOn(r),
                    r => r.GetComponent<PlayerLoot>().PendingPoints * (r == leader ? 1.5f : 1f));
                if (rich != null)
                {
                    Chase(rich, Goal.Chase);
                    return;
                }
            }

            // Sin objeto (o con hueco y una caja al lado): Item Box. Con más rivales, los objetos valen más.
            if (inventory != null && !inventory.IsFull)
            {
                ItemBox box = NearestAvailableBox(position, out float boxDistance);
                float boxRange = inventory.Count == 0 ? 10f + 4f * aggression + rivalCount : 4f;
                if (box != null && boxDistance < boxRange)
                {
                    SetGoal(Goal.ItemBox, box, box.transform.position);
                    return;
                }
            }

            // Se acaba el tiempo y ya no le da para saquear y vender: a pegar a quien lleve algo.
            bool noTimeToLoot = pending == 0 && timeLeft < TimeToSell(bestSellDistance + 6f, 30) + 2f;
            if (noTimeToLoot)
            {
                PlayerController anyone = BestRival(40f, r => Punchable(r) && r.TryGetComponent(out PlayerLoot l) && l.PendingPoints > 0,
                    r => r.GetComponent<PlayerLoot>().PendingPoints);
                if (anyone != null)
                {
                    Chase(anyone, Goal.Chase);
                    return;
                }
            }

            LootPoint shelf = BestLootPoint(position);
            if (shelf != null && !noTimeToLoot)
            {
                SetGoal(Goal.Loot, shelf, ClosestPoint(shelf, position));
                return;
            }

            if (pending > 0 && bestSell != null)
            {
                SetGoal(Goal.Sell, bestSell, ClosestPoint(bestSell, position));
                return;
            }

            StartWander();
        }

        bool WantsToSell(int pending, float fill, bool bagFull)
        {
            if (pending <= 0) return false;
            if (bagFull) return true;

            // Umbral: va primero → asegura antes; rivales cerca o muchos rivales → más riesgo de perderlo.
            float sellAt = sellAtFill;
            int gap = leaderBanked - myBanked;
            if (gap < 0) sellAt -= 0.25f * Mathf.Clamp01(-gap / Mathf.Max(100f, myBanked * 0.5f));
            else sellAt += 0.1f * aggression;
            sellAt -= 0.08f * Mathf.Min(rivalsNear, 2);
            sellAt -= 0.03f * Mathf.Max(0, rivalCount - 1);
            if (fill >= Mathf.Clamp(sellAt, 0.35f, 1f)) return true;

            if (bestSellDistance <= opportunisticSellDistance) return true;

            // ¿Le da tiempo a llegar y vender antes del final?
            return timeLeft < TimeToSell(bestSellDistance, pending) + endgameMargin;
        }

        // Segundos aproximados para llegar al punto de venta y vender.
        float TimeToSell(float distance, int points)
        {
            float hold = bestSell != null ? bestSell.HoldTimeFor(points, controller) : 2f;
            return distance / 4f + hold;
        }

        // Ya está junto a la estantería o el punto de venta y el guardia aún tardará en llegar: termina.
        bool BusyAndSafe()
        {
            if (guard == null || (goal != Goal.Sell && goal != Goal.Loot)) return false;
            bool atTarget = Flat(targetPoint - transform.position).magnitude <= reachDistance;
            return atTarget && guardDistance > guard.AttackRange + 3f && !(guard.IsChasing && guard.Target == controller);
        }

        void Chase(PlayerController rival, Goal chaseGoal)
        {
            if (goal != Goal.Chase && goal != Goal.Steal) chaseSince = Time.time;
            chaseTarget = rival;
            SetGoal(chaseGoal, null, rival.transform.position);
        }

        // Estantería / punto de venta al que no consigue llegar (rodeado de muebles, fuera de alcance): un rato fuera.
        bool Unreachable(Component item) => item != null && unreachable.TryGetValue(item, out float until) && Time.time < until;

        void SetGoal(Goal newGoal, Component newTarget, Vector3 point)
        {
            if (newTarget != target || newGoal != goal) goalSince = Time.time;
            bool changed = newGoal != goal || newTarget != target || (point - targetPoint).sqrMagnitude > 0.25f;
            goal = newGoal;
            target = newTarget;
            targetPoint = point;
            if (changed || corners.Count == 0) BuildPath(point);
        }

        void StartWander()
        {
            Vector3 random = transform.position + Random.insideUnitSphere * 8f;
            if (NavMesh.SamplePosition(random, out NavMeshHit hit, 4f, NavMesh.AllAreas)) random = hit.position;
            wanderUntil = Time.time + Random.Range(1f, 2.5f);
            SetGoal(Goal.Wander, null, random);
        }

        // Punto alcanzable en línea recta (sin atravesar paredes) lo más lejos posible del guardia, tirando hacia el objetivo.
        Vector3 FleePoint(Vector3 from, Vector3 threat)
        {
            Vector3 away = Flat(from - threat);
            away = away.sqrMagnitude > 0.01f ? away.normalized : transform.forward;
            Vector3 toGoal = Flat(targetPoint - from).normalized;
            if (!NavMesh.SamplePosition(from, out NavMeshHit start, 2f, NavMesh.AllAreas)) return from + away * 6f;

            Vector3 best = from + away * 6f;
            float bestScore = float.MinValue;
            for (int i = 0; i < 12; i++)
            {
                Vector3 direction = Quaternion.AngleAxis(i * 30f, Vector3.up) * away;
                if (Vector3.Dot(direction, away) < -0.2f) continue;
                Vector3 candidate = start.position + direction * 8f;
                if (NavMesh.Raycast(start.position, candidate, out NavMeshHit edge, NavMesh.AllAreas)) candidate = edge.position;
                float score = Flat(candidate - threat).magnitude + Vector3.Dot(direction, toGoal) * 1.5f;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }
            return best;
        }

        // ---------------- Moverse ----------------

        void BuildPath(Vector3 destination)
        {
            corners.Clear();
            cornerIndex = 0;
            Vector3 from = transform.position;
            // El destino se busca a la altura de los pies: si no, el punto de una estantería alta se pega a la NavMesh
            // que queda ENCIMA del mueble (isla inalcanzable) en vez de al suelo de al lado.
            if (NavMesh.SamplePosition(from, out NavMeshHit start, 2f, NavMesh.AllAreas) &&
                SampleFloor(destination, start.position.y, out Vector3 end) &&
                NavMesh.CalculatePath(start.position, end, NavMesh.AllAreas, path) &&
                path.status != NavMeshPathStatus.PathInvalid)
            {
                corners.AddRange(path.corners);
                // El último tramo, hasta el objetivo de verdad (la estantería no está sobre la NavMesh).
                corners.Add(destination);
                hasNavPath = true;
            }
            else
            {
                corners.Add(destination);
                hasNavPath = false;
            }
        }

        // Punto de la NavMesh del suelo (a la altura floorY) más cercano a point. La NavMesh también cubre la parte de
        // arriba de algunos muebles (islas inalcanzables): si la muestra cae ahí, prueba alrededor hasta dar con suelo.
        static bool SampleFloor(Vector3 point, float floorY, out Vector3 result)
        {
            Vector3 floorPoint = new(point.x, floorY, point.z);
            result = floorPoint;
            if (NavMesh.SamplePosition(floorPoint, out NavMeshHit hit, 3f, NavMesh.AllAreas) && Mathf.Abs(hit.position.y - floorY) < 0.5f)
            {
                result = hit.position;
                return true;
            }

            float best = float.MaxValue;
            bool found = false;
            for (float radius = 0.75f; radius <= 2.25f && !found; radius += 0.75f)
            {
                for (int i = 0; i < 12; i++)
                {
                    Vector3 probe = floorPoint + Quaternion.AngleAxis(i * 30f, Vector3.up) * Vector3.forward * radius;
                    if (!NavMesh.SamplePosition(probe, out hit, 0.6f, NavMesh.AllAreas) || Mathf.Abs(hit.position.y - floorY) >= 0.5f) continue;
                    float d = (hit.position - floorPoint).sqrMagnitude;
                    if (d < best)
                    {
                        best = d;
                        result = hit.position;
                        found = true;
                    }
                }
            }
            return found;
        }

        void Steer()
        {
            Vector3 position = transform.position;
            if (chaseTarget != null) targetPoint = chaseTarget.transform.position;

            float distanceToTarget = Flat(targetPoint - position).magnitude;
            bool arrived = AtInteractTarget(distanceToTarget);
            if (arrived) goalSince = Time.time;
            else if ((goal == Goal.Loot || goal == Goal.Sell || goal == Goal.ItemBox) && target != null && Time.time - goalSince > 8f)
            {
                unreachable[target] = Time.time + 30f;
                goalSince = Time.time;
                nextThink = 0f;
            }

            // Junto a la estantería o el punto de venta: quieto y manteniendo Interactuar.
            if (arrived)
            {
                // Primero encararse: la interacción es una esfera por delante (y la ayuda de giro del juego solo
                // busca cerca de hacia donde ya mira; de espaldas acabaría girándose hacia otra estantería).
                Vector3 toFace = Flat(FacePoint() - position);
                if (toFace.sqrMagnitude > 0.0025f && Vector3.Angle(Flat(transform.forward), toFace) > 30f && !controller.State.IsAction())
                {
                    input.SetAIState(controller.MoveInputFor(toFace) * 0.3f, false, false);
                    return;
                }

                bool keepHolding = goal == Goal.Loot
                    ? target is LootPoint shelf && shelf.IsAvailable && (loot == null || !loot.IsBagFull)
                    : loot != null && loot.PendingPoints > 0;
                input.SetAIState(Vector2.zero, false, keepHolding);
                stuckTimer = 0f;
                if (!keepHolding) nextThink = 0f;
                return;
            }

            // Pegado al rival que persigue: se encara y deja que Fight() golpee (o robe).
            float closeEnough = goal == Goal.Steal ? stealReach * 0.7f : punchRange * 0.8f;
            if (chaseTarget != null && distanceToTarget < closeEnough)
            {
                input.SetAIState(controller.MoveInputFor(targetPoint - position) * 0.3f, false, false);
                return;
            }

            while (cornerIndex < corners.Count - 1 && Flat(corners[cornerIndex] - position).sqrMagnitude < 0.36f) cornerIndex++;
            Vector3 waypoint = corners.Count > 0 ? corners[Mathf.Min(cornerIndex, corners.Count - 1)] : targetPoint;
            Vector3 direction = Flat(waypoint - position);
            if (direction.sqrMagnitude < 0.01f)
            {
                if (goal != Goal.Loot && goal != Goal.Sell) nextThink = 0f;
                input.SetAIState(Vector2.zero, false, false);
                return;
            }

            direction = direction.normalized + Avoidance(position, direction.normalized);
            // Sin camino de la NavMesh (no hay NavMesh horneada o no la encuentra): va en línea recta, así que
            // rodea lo que tenga delante con sondas.
            if (!hasNavPath) direction = Whiskers(position, direction.normalized, distanceToTarget);

            bool hurry = goal == Goal.Flee || goal == Goal.Steal || goal == Goal.Chase || goal == Goal.Pickup;
            float staminaFloor = hurry ? 0.15f : 0.35f;
            bool run = (distanceToTarget > runDistance || hurry) && controller.StaminaNormalized > staminaFloor && !controller.IsExhausted;
            input.SetAIState(controller.MoveInputFor(direction), run, false);

            // Atascado contra algo: un dash o un rodeo al azar.
            float moved = Flat(position - lastPosition).magnitude;
            lastPosition = position;
            // Pegado a la estantería o al mostrador sin poder acercarse más: ya está (ver AtInteractTarget).
            bool nearTarget = (goal == Goal.Loot || goal == Goal.Sell) && distanceToTarget <= reachDistance;
            pressTimer = nearTarget && moved < 0.02f ? pressTimer + Time.deltaTime : 0f;
            if (nearTarget) return;
            stuckTimer = moved < 0.01f ? stuckTimer + Time.deltaTime : 0f;
            if (stuckTimer > 1.2f)
            {
                stuckTimer = 0f;
                if (Random.value < 0.5f && controller.StaminaNormalized > 0.5f) input.AIPressDash();
                else StartWander();
            }
        }

        // Sondas por delante: si lo que hay en la dirección deseada es una pared, una estantería o un mueble, prueba
        // a girar cada vez más (hacia un lado fijo durante un rato) hasta encontrar hueco. Ignora jugadores, triggers
        // y el propio objetivo (a la estantería sí hay que llegar).
        Vector3 Whiskers(Vector3 position, Vector3 heading, float distanceToTarget)
        {
            float look = Mathf.Min(1.4f, distanceToTarget);
            if (look < 0.3f || !Blocked(position, heading, look)) return heading;

            if (Time.time >= sideBiasUntil)
            {
                // El lado más despejado.
                bool leftFree = !Blocked(position, Quaternion.AngleAxis(-45f, Vector3.up) * heading, look);
                bool rightFree = !Blocked(position, Quaternion.AngleAxis(45f, Vector3.up) * heading, look);
                sideBias = leftFree == rightFree ? (Random.value < 0.5f ? -1f : 1f) : leftFree ? -1f : 1f;
                sideBiasUntil = Time.time + 1.5f;
            }

            for (float angle = 30f; angle <= 150f; angle += 30f)
            {
                Vector3 candidate = Quaternion.AngleAxis(angle * sideBias, Vector3.up) * heading;
                if (!Blocked(position, candidate, look)) return candidate;
            }
            return Quaternion.AngleAxis(90f * sideBias, Vector3.up) * heading;
        }

        bool Blocked(Vector3 position, Vector3 direction, float distance)
        {
            int count = Physics.SphereCastNonAlloc(position + Vector3.up * 0.6f, 0.3f, direction, whiskerHits, distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider c = whiskerHits[i].collider;
                if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) continue;  // cosas que se apartan
                if (c.GetComponentInParent<PlayerController>() != null) continue;
                if (target != null && c.transform.IsChildOf(target.transform)) continue;
                if (whiskerHits[i].distance <= 0f) continue;  // ya lo estaba tocando al empezar
                return true;
            }
            return false;
        }

        // Llegado a la estantería / punto de venta: dentro del alcance real de la interacción (una esfera pequeña por
        // delante, PlayerController.InteractReach), o tan cerca como le deja su collider (empuja y no avanza).
        bool AtInteractTarget(float distance)
        {
            if (goal != Goal.Loot && goal != Goal.Sell) return false;
            if (distance <= Mathf.Min(reachDistance, controller.InteractReach * 0.85f)) return true;
            return distance <= reachDistance && pressTimer > 0.35f;
        }

        // Hacia dónde mirar al interactuar: entre el punto más cercano y el centro del objetivo (si está dentro de su
        // collider, el punto más cercano es él mismo y no serviría).
        Vector3 FacePoint()
        {
            if (target == null) return targetPoint;
            Bounds bounds = default;
            bool any = false;
            foreach (Collider c in target.GetComponentsInChildren<Collider>())
            {
                if (!c.enabled) continue;
                if (!any) bounds = c.bounds;
                else bounds.Encapsulate(c.bounds);
                any = true;
            }
            return any ? Vector3.Lerp(targetPoint, bounds.center, 0.5f) : targetPoint;
        }

        // Empujón lateral para rodear lo peligroso que tiene delante: plátanos armados, nubes de hongo, el guardia y
        // quien lleve palomitas encendidas. Lateral (no hacia atrás) para no quedarse frenado contra el camino.
        Vector3 Avoidance(Vector3 position, Vector3 heading)
        {
            Vector3 push = Vector3.zero;

            foreach (BananaTrap banana in bananas)
                if (banana != null && banana.IsDangerous)
                    push += Sidestep(position, heading, banana.transform.position, bananaAvoidRadius, 1.6f);

            foreach (MushroomCloud cloud in clouds)
                if (cloud != null && cloud.IsDangerFor(controller) && !controller.IsChiliActive)
                    push += Sidestep(position, heading, cloud.transform.position, cloud.CloudRadius + 0.8f, 2f);

            if (guard != null && !guard.IsStunning && goal != Goal.Flee)
                push += Sidestep(position, heading, guard.transform.position, guard.DetectionRange, 1.2f);

            if (!PopcornBomb.IsArmedOn(controller) && !controller.IsChiliActive)
                foreach (PlayerController other in Players())
                    if (other != controller && other.IsSpawned && PopcornBomb.IsArmedOn(other))
                        push += Sidestep(position, heading, other.transform.position, 4f, 1.4f);

            return push;
        }

        static Vector3 Sidestep(Vector3 position, Vector3 heading, Vector3 hazard, float radius, float weight)
        {
            Vector3 away = Flat(position - hazard);
            float distance = away.magnitude;
            if (distance > radius) return Vector3.zero;
            float strength = weight * (1f - distance / radius);

            // Ya dentro y muy cerca: salir por donde sea.
            if (distance < radius * 0.35f) return (distance > 0.01f ? away / distance : Vector3.Cross(Vector3.up, heading)) * strength;

            // Detrás: no estorba.
            if (Vector3.Dot(-away, heading) < -0.3f * distance) return Vector3.zero;

            Vector3 lateral = away - Vector3.Dot(away, heading) * heading;
            if (lateral.sqrMagnitude < 0.0004f) lateral = Vector3.Cross(Vector3.up, heading);
            return lateral.normalized * strength;
        }

        // ---------------- Pelear ----------------

        void Fight()
        {
            bool cloaked = AntifasCloak.IsCloaked(controller);

            // Invisible: el botón de objeto roba (AntifasCloak instala UseItemOverride). Nada de golpes, que no delate.
            if (cloaked)
            {
                if (Time.time >= nextSteal && FindRival(stealReach, r => r.TryGetComponent(out PlayerLoot l) && l.BankedPoints > 0) != null)
                {
                    nextSteal = Time.time + 0.3f;
                    PressUseItem();
                }
                return;
            }

            bool popcorn = PopcornBomb.IsArmedOn(controller);
            PlayerController rival = FindRival(punchRange, Punchable);
            if (rival == null || Time.time < nextPunchRoll) return;

            nextPunchRoll = Time.time + 0.25f;
            float rate = punchRate * Mathf.Lerp(0.6f, 1.6f, aggression);
            if (chaseTarget == rival) rate *= 2f;
            if (goal == Goal.Sell) rate *= 0.5f;
            if (rival.TryGetComponent(out PlayerLoot rivalLoot) && rivalLoot.BagFillNormalized > 0.3f) rate *= 1.3f;
            if (popcorn) rate *= 4f;  // pasarla cuanto antes
            if (Random.value < rate * 0.25f && (controller.StaminaNormalized > 0.25f || popcorn))
            {
                input.AIPressUse();
                useRelease = Time.time + Random.Range(0.05f, 0.12f);
            }
        }

        // ---------------- Objetos ----------------

        const float UseThreshold = 0.7f;

        void UseItems()
        {
            if (inventory == null || AntifasCloak.IsCloaked(controller) || Time.time < nextItemTry) return;
            nextItemTry = Time.time + Random.Range(0.35f, 0.7f);
            if (inventory.IsRouletteSpinning) return;

            // La mejor ranura para ahora mismo.
            int bestSlot = -1;
            float bestUrgency = 0f;
            for (int slot = 0; slot < inventory.Count; slot++)
            {
                ItemData item = inventory.GetItemAt(slot);
                if (item == null || !item.CanUse(controller)) continue;
                float urgency = ItemUrgency(item);
                if (urgency > bestUrgency)
                {
                    bestUrgency = urgency;
                    bestSlot = slot;
                }
            }
            if (bestSlot < 0 || bestUrgency < UseThreshold) return;

            if (bestSlot == inventory.EquippedSlot)
            {
                if (Random.value < 0.85f) PressUseItem();
            }
            else if (inventory.CanSwitch && Time.time >= nextSwitch)
            {
                nextSwitch = Time.time + 0.8f;
                input.AIPressSwitchItem();
            }
        }

        // Cuánto le conviene usar este objeto ahora (≥ UseThreshold = úsalo). Cuanto más tiempo lo lleva, menos exige.
        float ItemUrgency(ItemData item)
        {
            ItemEffect effect = item.Effect;
            float patience = item == inventory.EquippedItem && itemHeldSince >= 0f ? Mathf.Clamp01((Time.time - itemHeldSince) / 40f) * 0.25f : 0f;
            bool threatened = Time.time - lastHitTime < 1.5f;
            float fill = loot != null ? loot.BagFillNormalized : 0f;

            switch (effect)
            {
                case ChiliEffect:
                {
                    // Defensa: palomitas encendidas cerca, le están pegando con la bolsa cargada, o un rival encima.
                    if (FindRival(4f, r => PopcornBomb.IsArmedOn(r)) != null && !PopcornBomb.IsArmedOn(controller)) return 1f;
                    if (threatened && fill > 0.3f) return 1f;
                    if (fill >= 0.5f && FindRival(2.5f, r => !r.State.IsGrounded()) != null) return 0.8f;
                    return nearestRivalDistance < 4f ? 0.45f + patience : 0f;
                }

                case EnergyDrinkEffect:
                {
                    if (guardThreat) return 1f;
                    if (PopcornBomb.IsArmedOn(controller) && nearestRivalDistance > 5f) return 1f;
                    if (goal == Goal.Sell && bestSellDistance > 14f) return 0.9f;
                    if ((goal == Goal.Chase || goal == Goal.Steal) && chaseTarget != null &&
                        Flat(chaseTarget.transform.position - transform.position).magnitude > 5f) return 0.85f;
                    // Acelera también las acciones: en una estantería con la bolsa casi vacía saquea más rápido.
                    if (goal == Goal.Loot && Flat(targetPoint - transform.position).magnitude <= reachDistance && fill < 0.4f) return 0.75f;
                    return 0.3f + patience;
                }

                case PopcornEffect:
                {
                    // Solo encenderla con alguien a mano para pasársela (mejor si es el líder).
                    PlayerController victim = FindRival(4.5f, Punchable);
                    if (victim == null) return 0f;
                    return 0.75f + (victim == leader ? 0.2f : 0f) + patience;
                }

                case AntifasEffect:
                {
                    // Robo: hace falta un rival con puntos vendidos a una distancia que dé tiempo a llegar invisible.
                    PlayerController mark = BestRival(8f, r => r.TryGetComponent(out PlayerLoot l) && l.BankedPoints >= Mathf.Max(30, myBanked * 0.3f),
                        r => r.GetComponent<PlayerLoot>().BankedPoints);
                    if (mark == null) return 0f;
                    return 0.75f + (mark == leader ? 0.2f : 0f) + patience;
                }

                case TomatoEffect:
                case BananaEffect:  // también el hongo (MushroomEffect hereda de BananaEffect)
                    return ThrowUrgency(effect, patience);

                case AlarmMineEffect:
                {
                    // Mina a los pies: plantarla con un rival pisándole los talones (o pegándole), donde va a pasar.
                    if (nearestRival == null || controller.IsAlarmStuck) return 0f;
                    if (threatened && nearestRivalDistance < 4f) return 1f;
                    if (nearestRivalDistance < 6f && chaseTarget != nearestRival) return 0.6f + patience;
                    return 0f;
                }

                case FoamExtinguisherEffect:
                {
                    // Un toque pone el muro delante: sirve para cortarle el paso a un rival que viene de frente.
                    PlayerController rival = nearestRival;
                    if (rival == null || !rival.IsSpawned) return 0f;
                    Vector3 toRival = Flat(rival.transform.position - transform.position);
                    float distance = toRival.magnitude;
                    if (distance < 2f || distance > 6f) return 0f;
                    if (Vector3.Angle(Flat(transform.forward), toRival) > 35f) return 0f;
                    bool coming = Vector3.Dot(rival.ObservedVelocity, -toRival.normalized) > 1.5f;
                    return (threatened || coming ? 0.85f : 0.35f) + patience + (fill > 0.4f ? 0.15f : 0f);
                }

                default:
                    return nearestRivalDistance <= itemRange ? 0.75f : 0f;
            }
        }

        // Objetos que se lanzan con autoapuntado: van al rival visible más cercano. Merece la pena si lleva mucho en
        // la bolsa, va primero, le está acosando o está quieto saqueando (blanco fácil).
        float ThrowUrgency(ItemEffect effect, float patience)
        {
            PlayerController victim = nearestRival;
            if (victim == null || !victim.IsSpawned || !CanSee(victim)) return 0f;
            float range = effect.MaxAimRange > 0f ? effect.MaxAimRange : itemRange;
            float distance = Flat(victim.transform.position - transform.position).magnitude;
            if (distance > range * 0.9f || distance < 1f) return 0f;
            if (victim.IsChiliActive || victim.IsInvulnerable || victim.State.IsGrounded()) return 0f;

            // El tomate va recto: necesita línea de visión.
            if (effect is TomatoEffect && !HasLineOfSight(victim)) return 0f;

            float value = 0.25f + aggression * 0.3f + patience;
            if (victim.TryGetComponent(out PlayerLoot victimLoot)) value += victimLoot.BagFillNormalized * 0.5f;
            if (victim == leader) value += 0.25f;
            if (distance < 3f && Time.time - lastHitTime < 3f) value += 0.4f;          // me está pegando
            if (victim.State == PlayerState.Interact) value += effect is MushroomEffect ? 0.4f : 0.25f;
            if (chaseTarget == victim) value += 0.2f;
            return value;
        }

        void PressUseItem()
        {
            input.AIPressUseItem();
            // Toque = autoapuntado (mantener > manualAimDelay sería apuntar a mano). El extintor rocía mientras se
            // mantiene: un rato, girando con el movimiento, deja un murito.
            ItemData equipped = inventory != null ? inventory.EquippedItem : null;
            bool continuous = equipped != null && equipped.Effect != null && equipped.Effect.ContinuousUse;
            useItemRelease = Time.time + (continuous ? Random.Range(0.5f, 0.9f) : 0.05f);
        }

        void TrackHeldItem()
        {
            ItemData equipped = inventory != null ? inventory.EquippedItem : null;
            if (equipped == lastEquipped) return;
            lastEquipped = equipped;
            itemHeldSince = equipped != null ? Time.time : -1f;
        }

        void ReleaseButtons()
        {
            if (useRelease >= 0f && Time.time >= useRelease)
            {
                useRelease = -1f;
                input.AIReleaseUse();
            }
            if (useItemRelease >= 0f && Time.time >= useItemRelease)
            {
                useItemRelease = -1f;
                input.AIReleaseUseItem();
            }
        }

        // ---------------- Rivales ----------------

        static List<PlayerController> Players()
        {
            if (playersFrame == Time.frameCount) return players;
            playersFrame = Time.frameCount;
            players.Clear();
            players.AddRange(PlayerController.All);
            return players;
        }

        // Invisible con el antifaz: la IA tampoco lo ve.
        bool CanSee(PlayerController other) => !AntifasCloak.IsCloaked(other);

        bool Punchable(PlayerController other) =>
            CanSee(other) && !other.State.IsGrounded() && !other.IsInvulnerable && !other.IsChiliActive;

        PlayerController FindRival(float range, System.Predicate<PlayerController> filter)
        {
            PlayerController best = null;
            float bestDistance = range * range;
            foreach (PlayerController other in Players())
            {
                if (other == controller || other == null || !other.IsSpawned || other.State.IsGrounded() || !CanSee(other)) continue;
                float distance = Flat(other.transform.position - transform.position).sqrMagnitude;
                if (distance > bestDistance || (filter != null && !filter(other))) continue;
                bestDistance = distance;
                best = other;
            }
            return best;
        }

        // El rival que más vale (value / distancia) dentro de range.
        PlayerController BestRival(float range, System.Predicate<PlayerController> filter, System.Func<PlayerController, float> value)
        {
            PlayerController best = null;
            float bestScore = 0f;
            foreach (PlayerController other in Players())
            {
                if (other == controller || other == null || !other.IsSpawned || !CanSee(other)) continue;
                float distance = Flat(other.transform.position - transform.position).magnitude;
                if (distance > range || (filter != null && !filter(other))) continue;
                float score = value(other) / (distance + 3f);
                if (score > bestScore || best == null)
                {
                    bestScore = score;
                    best = other;
                }
            }
            return best;
        }

        bool HasLineOfSight(PlayerController other)
        {
            Vector3 from = transform.position + Vector3.up * 1f;
            Vector3 to = other.transform.position + Vector3.up * 1f;
            foreach (RaycastHit hit in Physics.RaycastAll(from, to - from, Vector3.Distance(from, to), Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                PlayerController owner = hit.collider.GetComponentInParent<PlayerController>();
                if (owner == controller || owner == other) continue;
                return false;
            }
            return true;
        }

        // ---------------- Escena ----------------

        static void ScanScene()
        {
            if (sellPoints == null || Time.time >= nextSceneScan)
            {
                nextSceneScan = Time.time + 5f;
                sellPoints = FindObjectsByType<SellPoint>(FindObjectsSortMode.None);
                itemBoxes = FindObjectsByType<ItemBox>(FindObjectsSortMode.None);
                guards = FindObjectsByType<Enemy_logic>(FindObjectsSortMode.None);
                if (matchTimer == null) matchTimer = FindFirstObjectByType<MatchTimer>();
            }

            // Lo que aparece y desaparece (loot tirado, plátanos, nubes): más a menudo.
            if (Time.time >= nextDynamicScan)
            {
                nextDynamicScan = Time.time + 0.25f;
                drops = FindObjectsByType<DroppedLoot>(FindObjectsSortMode.None);
                bananas = FindObjectsByType<BananaTrap>(FindObjectsSortMode.None);
                clouds = FindObjectsByType<MushroomCloud>(FindObjectsSortMode.None);
            }
        }

        static Enemy_logic NearestGuard(Vector3 position, out float distance)
        {
            Enemy_logic best = null;
            distance = float.PositiveInfinity;
            if (guards == null) return null;
            foreach (Enemy_logic g in guards)
            {
                if (g == null || !g.isActiveAndEnabled || !g.IsSpawned) continue;
                // El guardia mide en 3D (Vector3.Distance): igual aquí.
                float d = Vector3.Distance(g.transform.position, position);
                if (d < distance)
                {
                    distance = d;
                    best = g;
                }
            }
            return best;
        }

        // ¿Está este punto dentro de la zona que vigila el guardia?
        bool InGuardZone(Vector3 point, float extra = 1f) =>
            guard != null && !guard.IsStunning && Vector3.Distance(guard.transform.position, point) < guard.DetectionRange + extra;

        SellPoint BestSellPoint(Vector3 position, out float distance)
        {
            SellPoint best = null;
            distance = float.PositiveInfinity;
            float bestScore = float.MaxValue;
            if (sellPoints == null) return null;
            foreach (SellPoint point in sellPoints)
            {
                if (point == null || !point.isActiveAndEnabled) continue;
                Vector3 closest = ClosestPoint(point, position);
                float d = Flat(closest - position).magnitude;
                float score = d + (InGuardZone(closest) ? 15f : 0f) + (Unreachable(point) ? 50f : 0f);
                if (point == target && goal == Goal.Sell) score -= 2f;  // no cambiar de idea por poco
                if (score < bestScore)
                {
                    bestScore = score;
                    best = point;
                    distance = d;
                }
            }
            return best;
        }

        LootPoint BestLootPoint(Vector3 position)
        {
            LootPoint best = null;
            float bestScore = float.MaxValue;
            foreach (LootPoint point in LootPoint.All)
            {
                if (point == null || !point.IsAvailable || Unreachable(point)) continue;
                // Nevera que está usando otro: no.
                if (point.ExclusiveUse && point.CurrentUserClientId >= 0 && point.CurrentUserClientId != (int)controller.PlayerKey) continue;

                Vector3 spot = point.transform.position;
                float score = Flat(spot - position).magnitude;
                if (point.IsDoublePoints) score *= 0.5f;
                // El guardia patrulla por ahí: mejor otra.
                if (InGuardZone(spot)) score += 12f;
                // Rivales ya en ella: competencia y golpes.
                foreach (PlayerController other in Players())
                    if (other != controller && other.IsSpawned && Flat(other.transform.position - spot).sqrMagnitude < 6.25f)
                        score += 4f * (1.2f - aggression);
                // Un poco de variedad entre IAs para que no vayan todas a la misma.
                score += (Mathf.Abs(point.GetInstanceID() + controller.LocalSlot * 7919) % 5) * 0.6f;
                if (point == target && goal == Goal.Loot) score -= 2f;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = point;
                }
            }
            return best;
        }

        DroppedLoot BestDrop(Vector3 position)
        {
            DroppedLoot best = null;
            float bestScore = 0f;
            foreach (DroppedLoot drop in drops)
            {
                if (drop == null || !drop.CanBePickedBy(loot)) continue;
                Vector3 spot = drop.transform.position;
                float distance = Flat(spot - position).magnitude;
                if (distance > pickupRange * Mathf.Lerp(0.8f, 1.3f, aggression) || InGuardZone(spot, 0f)) continue;
                float score = drop.Points / (distance + 2f);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = drop;
                }
            }
            return best;
        }

        ItemBox NearestAvailableBox(Vector3 position, out float distance)
        {
            ItemBox best = null;
            distance = float.MaxValue;
            if (itemBoxes == null) return null;
            foreach (ItemBox box in itemBoxes)
            {
                if (box == null || !box.IsAvailable || Unreachable(box) || InGuardZone(box.transform.position, 0f)) continue;
                float d = Flat(box.transform.position - position).magnitude;
                if (d < distance)
                {
                    distance = d;
                    best = box;
                }
            }
            return best;
        }

        // Punto del objetivo más cercano (borde de su collider): la estantería es grande y su centro queda dentro.
        static Vector3 ClosestPoint(Component item, Vector3 from)
        {
            Collider best = null;
            float bestDistance = float.MaxValue;
            foreach (Collider c in item.GetComponentsInChildren<Collider>())
            {
                if (!c.enabled) continue;
                float d = (c.ClosestPoint(from) - from).sqrMagnitude;
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = c;
                }
            }
            return best != null ? best.ClosestPoint(from) : item.transform.position;
        }

        static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);

        void OnDrawGizmosSelected()
        {
            if (!Application.isPlaying) return;
            Gizmos.color = goal switch
            {
                Goal.Flee => Color.red,
                Goal.Chase or Goal.Steal => new Color(1f, 0.5f, 0f),
                Goal.Sell => Color.green,
                Goal.Pickup => Color.cyan,
                _ => Color.yellow,
            };
            Gizmos.DrawLine(transform.position + Vector3.up, targetPoint + Vector3.up);
            for (int i = Mathf.Max(0, cornerIndex); i < corners.Count - 1; i++) Gizmos.DrawLine(corners[i], corners[i + 1]);
        }
    }
}
