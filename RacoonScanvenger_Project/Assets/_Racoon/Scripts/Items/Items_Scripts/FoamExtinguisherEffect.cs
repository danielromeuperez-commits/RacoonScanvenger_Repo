using System;
using Racoon.Player;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Extintor de espuma (Item Box). Chorro continuo mientras se mantiene el botón: gasta el depósito por tiempo
    /// (PlayerController.FoamRemaining, que enseña el manómetro) y va soltando raciones de espuma donde cae. Donde ya hay
    /// un montón (FoamWall), lo hace crecer; si está lleno, se derrama al lado. Moviendo el punto rápido queda una
    /// barrera larga y fina; despacio o quieto, un montón gordo que frena más. Al vaciarse, el objeto se gasta.
    ///
    /// La espuma no atraviesa nada: si algo se interpone entre la boquilla y el punto, cae delante.
    /// Sin asistencia contra rivales: va donde se apunta, no encima de nadie. El chorro lo pinta PlayerFoamFX.
    /// </summary>
    [Serializable]
    public class FoamExtinguisherEffect : ItemEffect
    {
        [Tooltip("PF_FoamWall (NetworkObject + FoamWall): una bola de espuma.")]
        [SerializeField] NetworkObject wallPrefab;

        [Tooltip("Manómetro del nivel de espuma (PF_HUD_NivelEspuma): sale junto al jugador mientras lleva el extintor.")]
        [SerializeField] GameObject foamGaugePrefab;

        [Header("Depósito")]
        [Tooltip("Segundos de chorro con el depósito lleno.")]
        [SerializeField, Min(0.5f)] float tankSeconds = 4f;
        [Tooltip("Segundos entre raciones de espuma mientras sale el chorro.")]
        [SerializeField, Min(0.05f)] float servingInterval = 0.1f;

        [Header("Espuma")]
        [Tooltip("Una ración que cae a menos de esto de un montón lo hace crecer en vez de crear otro (m).")]
        [SerializeField, Min(0.1f)] float mergeDistance = 0.38f;
        [Tooltip("Segundos que aguanta la espuma antes de deshacerse.")]
        [SerializeField, Min(1f)] float wallDuration = 20f;

        [Header("Apuntar")]
        [Tooltip("Distancia del punto al empezar a rociar (delante del jugador).")]
        [SerializeField, Min(0.5f)] float tapDistance = 1.4f;
        [Tooltip("Alcance máximo del chorro (m).")]
        [SerializeField, Min(1f)] float maxAimRange = 3.5f;
        [Tooltip("Lo más cerca que cae (m): si no, la espuma saldría encima de uno mismo.")]
        [SerializeField, Min(0.5f)] float minAimRange = 1.1f;
        [Tooltip("Velocidad a la que el chorro persigue al punto (m/s): pesa, no salta de un lado a otro.")]
        [SerializeField, Min(1f)] float jetSpeed = 7f;
        [Tooltip("Capas contra las que se busca el suelo bajo la espuma.")]
        [SerializeField] LayerMask groundMask = 1 << 0 | 1 << 3;
        [Tooltip("Capas que cortan el chorro (paredes, muebles...). Los jugadores no lo cortan.")]
        [SerializeField] LayerMask blockMask = ~(1 << 2 | 1 << 5 | 1 << 8);

        [Header("Boquilla")]
        [Tooltip("De dónde sale la espuma, relativo al jugador (+Z delante, +X derecha). Coincide con la boquilla del " +
                 "modelo equipado (ITEM_Extinguisher: Held On Body).")]
        [SerializeField] Vector3 nozzleOffset = new(0.25f, 0.3f, 0.34f);

        const float ProbeHeight = 1.5f, ProbeDepth = 4f, MinFree = 0.35f;
        static readonly RaycastHit[] hits = new RaycastHit[16];

        public override float MaxAimRange => maxAimRange;
        public override float ThrowGravityScale => 0f;
        public override bool AimAssist => false;
        public override bool ContinuousUse => true;
        public override float SprayInterval => servingInterval;
        public override float SpraySpeed => jetSpeed;
        public override GameObject OwnerHudPrefab => foamGaugePrefab;

        // Murito de los bots (tres montones pequeños de golpe): parte del depósito que gasta.
        const float BurstCost = 0.25f;

        FoamWall Foam => wallPrefab != null ? wallPrefab.GetComponent<FoamWall>() : null;

        /// <summary>Material de la espuma (para el chorro).</summary>
        public Material FoamMaterial => Foam != null ? Foam.FoamMaterial : null;

        /// <summary>Distancia a la que empieza el punto al rociar.</summary>
        public float StartDistance => Mathf.Clamp(tapDistance, minAimRange, maxAimRange);

        /// <summary>Punto de la boquilla en el mundo.</summary>
        public Vector3 Nozzle(PlayerController user) => user.transform.TransformPoint(nozzleOffset);

        // UseItemRpc (un toque, sin chorro): suelta un murito de tres montones atravesado delante.
        public override bool ConsumesOnUse(PlayerController user) =>
            user == null || user.FoamRemaining <= BurstCost + 0.001f;

        public override void ServerUse(PlayerController user, ItemData item) => ServerUseAt(user, item, DefaultTarget(user));

        public override void ServerUse(PlayerController user, ItemData item, bool dropBehind) =>
            ServerUseAt(user, item, DefaultTarget(user));

        public override void ServerUseAt(PlayerController user, ItemData item, Vector3 target)
        {
            if (user == null || !NetworkManager.Singleton.IsServer) return;
            Vector3 right = Vector3.Cross(Vector3.up, Forward(user));
            for (int i = -1; i <= 1; i++)
                if (TryGetSprayPreview(user, target + right * (i * 0.7f), out Vector3 point, out _, out _))
                    ServerDeposit(user, point, 2f);
            ServerSpend(user, item, BurstCost);
        }

        public override bool ServerSprayAt(PlayerController user, ItemData item, Vector3 target)
        {
            if (user == null || !NetworkManager.Singleton.IsServer) return false;
            if (user.FoamRemaining <= 0.001f) return true;
            if (TryGetSprayPreview(user, target, out Vector3 point, out _, out _)) ServerDeposit(user, point, 1f);
            return ServerSpend(user, item, servingInterval / Mathf.Max(servingInterval, tankSeconds));
        }

        // true = el depósito se ha vaciado. Sin el objeto (ya gastado por UseItemRpc) o vacío, el siguiente viene lleno.
        static bool ServerSpend(PlayerController user, ItemData item, float cost)
        {
            float spent = 1f - user.FoamRemaining + cost;
            bool stillHeld = user.TryGetComponent(out PlayerInventory inventory) && inventory.Contains(item);
            bool empty = spent >= 0.999f;
            user.ServerSetFoamSpent(!stillHeld || empty ? 0f : spent);
            return empty;
        }

        // Una ración cae en el punto: engorda el montón que haya, se derrama al lado si está lleno, o empieza otro.
        void ServerDeposit(PlayerController user, Vector3 point, float servings)
        {
            if (wallPrefab == null) return;
            FoamWall pile = FoamWall.Nearest(point, mergeDistance);
            if (pile != null && pile.IsFull)
            {
                pile.ServerGrow(0f);
                FoamWall full = pile;
                float start = UnityEngine.Random.Range(0f, 360f);
                bool spilled = false;
                for (int i = 0; i < 5 && !spilled; i++)
                {
                    Vector3 side = full.transform.position + Quaternion.Euler(0f, start + i * 72f, 0f) * Vector3.forward * 0.6f;
                    // Que no se derrame detrás de una pared ni encima de quien rocía.
                    if (!TryGetSprayPreview(user, side, out Vector3 spill, out _, out _)) continue;
                    pile = FoamWall.Nearest(spill, mergeDistance);
                    if (pile != null && pile.IsFull) continue;
                    point = spill;
                    spilled = true;
                }
                if (!spilled) return;
            }

            if (pile != null)
            {
                pile.ServerGrow(servings);
                return;
            }

            NetworkObject blob = UnityEngine.Object.Instantiate(wallPrefab, point, Quaternion.identity);
            if (blob.TryGetComponent(out FoamWall foam)) foam.ServerSetup(servings, wallDuration);
            blob.Spawn();
        }

        // Punto al alcance en la dirección apuntada; si algo corta el chorro, la bola cae delante del obstáculo.
        public override bool TryGetSprayPreview(PlayerController user, Vector3 target, out Vector3 point, out float radius,
            out bool blocked)
        {
            radius = Foam != null ? Foam.SmallRadius : 0.5f;
            blocked = false;
            Vector3 origin = user.transform.position;
            Vector3 offset = Vector3.ProjectOnPlane(target - origin, Vector3.up);
            float distance = offset.magnitude;
            Vector3 direction = distance > 0.01f ? offset / distance : Forward(user);
            distance = Mathf.Clamp(distance, minAimRange, maxAimRange);
            point = origin + direction * distance;

            // Rayo a la altura de la boquilla, desde el centro del jugador (que no se salte una pared pegada).
            Vector3 from = new(origin.x, Nozzle(user).y, origin.z);
            Vector3 to = new(point.x, from.y, point.z);
            Vector3 ray = to - from;
            float length = ray.magnitude;
            if (length > 0.01f)
            {
                Vector3 dir = ray / length;
                float nearest = float.MaxValue;
                int count = Physics.SphereCastNonAlloc(from, 0.12f, dir, hits, length + radius * 0.5f, blockMask,
                    QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    Collider c = hits[i].collider;
                    if (hits[i].distance <= 0f || c.GetComponentInParent<PlayerController>() != null) continue;
                    if (hits[i].distance < nearest) nearest = hits[i].distance;
                }
                if (nearest < float.MaxValue)
                {
                    float free = nearest - radius * 0.7f;
                    if (free < MinFree)
                    {
                        point = to;
                        point.y = origin.y;
                        blocked = true;
                        return false;
                    }
                    if (free < (to - from).magnitude)
                    {
                        to = from + dir * free;
                        blocked = true;
                    }
                }
            }

            point = new Vector3(to.x, GroundHeight(to, origin.y), to.z);
            return true;
        }

        // Para el apuntado: el chorro va recto de la boquilla a la espuma.
        public override bool TryGetThrowAt(PlayerController user, Vector3 target, out Vector3 spawnPosition, out Vector3 velocity)
        {
            spawnPosition = Nozzle(user);
            TryGetSprayPreview(user, target, out Vector3 point, out _, out _);
            velocity = (point + Vector3.up * 0.15f - spawnPosition).normalized * 12f;
            return true;
        }

        public override bool TryGetThrow(PlayerController user, bool dropBehind, out Vector3 spawnPosition, out Vector3 velocity) =>
            TryGetThrowAt(user, DefaultTarget(user), out spawnPosition, out velocity);

        Vector3 DefaultTarget(PlayerController user) => user.transform.position + Forward(user) * StartDistance;

        static Vector3 Forward(PlayerController user)
        {
            Vector3 forward = Vector3.ProjectOnPlane(user.transform.forward, Vector3.up).normalized;
            return forward.sqrMagnitude < 0.0001f ? Vector3.forward : forward;
        }

        float GroundHeight(Vector3 point, float fallback)
        {
            Vector3 from = new(point.x, fallback + ProbeHeight, point.z);
            int count = Physics.RaycastNonAlloc(from, Vector3.down, hits, ProbeDepth, groundMask, QueryTriggerInteraction.Ignore);
            float best = fallback;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                if (hits[i].distance < bestDistance)
                {
                    bestDistance = hits[i].distance;
                    best = hits[i].point.y;
                }
            }
            return best;
        }
    }
}
