using System;
using Racoon.Player;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Extintor de espuma (Item Box). Se rocía mientras se mantiene el botón: cada vez que el punto de apuntado avanza
    /// deja una bola de espuma (FoamWall) con collider donde cae, y gasta un poco del depósito
    /// (PlayerController.FoamRemaining, que enseña el manómetro). Moviendo el punto (o andando) se dibujan muros libres,
    /// con la forma que se quiera, hasta vaciar el depósito; entonces el objeto se gasta.
    ///
    /// La espuma no atraviesa nada: si algo se interpone entre la boquilla y el punto, la bola cae delante.
    /// Sin asistencia contra rivales: va donde se apunta, no encima de nadie.
    /// </summary>
    [Serializable]
    public class FoamExtinguisherEffect : ItemEffect
    {
        [Tooltip("PF_FoamWall (NetworkObject + FoamWall + BoxCollider): una bola de espuma.")]
        [SerializeField] NetworkObject wallPrefab;

        [Tooltip("Manómetro del nivel de espuma (PF_HUD_NivelEspuma): sale junto al jugador mientras lleva el extintor.")]
        [SerializeField] GameObject foamGaugePrefab;

        [Header("Depósito")]
        [Tooltip("Parte del depósito que gasta cada bola (1/16 = 16 bolas, unos 8 m de muro).")]
        [SerializeField, Range(0.02f, 0.5f)] float blobCost = 1f / 16f;

        [Header("Bolas de espuma")]
        [Tooltip("Radio de cada bola (m).")]
        [SerializeField, Min(0.2f)] float blobRadius = 0.42f;
        [Tooltip("Alto de la espuma (m). El mapache mide ~0,8.")]
        [SerializeField, Min(0.3f)] float wallHeight = 1f;
        [Tooltip("Separación entre bolas al rociar (m): menos que el diámetro, para que se toquen.")]
        [SerializeField, Min(0.1f)] float blobSpacing = 0.5f;
        [Tooltip("Segundos entre bolas como mínimo (si el punto va muy rápido).")]
        [SerializeField, Min(0.02f)] float blobInterval = 0.07f;
        [Tooltip("Segundos que aguanta cada bola antes de deshacerse.")]
        [SerializeField, Min(1f)] float wallDuration = 20f;

        [Header("Apuntar")]
        [Tooltip("Distancia del punto al empezar a rociar (delante del jugador).")]
        [SerializeField, Min(0.5f)] float tapDistance = 1.4f;
        [Tooltip("Alcance máximo del chorro (m).")]
        [SerializeField, Min(1f)] float maxAimRange = 3.5f;
        [Tooltip("Lo más cerca que cae (m): si no, la espuma saldría encima de uno mismo.")]
        [SerializeField, Min(0.5f)] float minAimRange = 0.8f;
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
        public override float SpraySpacing => blobSpacing;
        public override float SprayInterval => blobInterval;
        public override GameObject OwnerHudPrefab => foamGaugePrefab;

        /// <summary>Gasto de cada bola (para el manómetro).</summary>
        public float BlobCost => blobCost;

        /// <summary>Distancia a la que empieza el punto al rociar.</summary>
        public float StartDistance => Mathf.Clamp(tapDistance, minAimRange, maxAimRange);

        /// <summary>Punto de la boquilla en el mundo.</summary>
        public Vector3 Nozzle(PlayerController user) => user.transform.TransformPoint(nozzleOffset);

        // Los bots usan el botón de un toque (UseItemRpc): sueltan un murito de tres bolas atravesado delante.
        public override bool ConsumesOnUse(PlayerController user) =>
            user == null || user.FoamRemaining <= blobCost * 3f + 0.001f;

        public override void ServerUse(PlayerController user, ItemData item) => ServerUseAt(user, item, DefaultTarget(user));

        public override void ServerUse(PlayerController user, ItemData item, bool dropBehind) =>
            ServerUseAt(user, item, DefaultTarget(user));

        public override void ServerUseAt(PlayerController user, ItemData item, Vector3 target)
        {
            if (user == null) return;
            Vector3 right = Vector3.Cross(Vector3.up, Forward(user));
            for (int i = -1; i <= 1; i++)
                if (ServerSprayAt(user, item, target + right * (i * blobSpacing))) return;
        }

        public override bool ServerSprayAt(PlayerController user, ItemData item, Vector3 target)
        {
            if (user == null || !NetworkManager.Singleton.IsServer) return false;
            float remaining = user.FoamRemaining;
            if (remaining <= 0.001f) return true;

            if (wallPrefab != null && TryGetSprayPreview(user, target, out Vector3 point, out float radius, out _))
            {
                Vector3 nozzle = Nozzle(user);
                Vector3 flat = Vector3.ProjectOnPlane(point - nozzle, Vector3.up);
                Quaternion rotation = flat.sqrMagnitude > 0.001f ? Quaternion.LookRotation(flat, Vector3.up) : user.transform.rotation;
                NetworkObject blob = UnityEngine.Object.Instantiate(wallPrefab, point, rotation);
                if (blob.TryGetComponent(out FoamWall foam))
                    foam.ServerSetup(user, nozzle, new Vector3(radius, wallHeight, radius), wallDuration);
                blob.Spawn();
            }

            // Sin el objeto (ya gastado por UseItemRpc) o vacío: el siguiente extintor viene lleno.
            float spent = 1f - remaining + blobCost;
            bool stillHeld = user.TryGetComponent(out PlayerInventory inventory) && inventory.Contains(item);
            bool empty = spent >= 0.999f;
            user.ServerSetFoamSpent(!stillHeld || empty ? 0f : spent);
            return empty;
        }

        // Punto al alcance en la dirección apuntada; si algo corta el chorro, la bola cae delante del obstáculo.
        public override bool TryGetSprayPreview(PlayerController user, Vector3 target, out Vector3 point, out float radius,
            out bool blocked)
        {
            radius = blobRadius;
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
                    if (hits[i].distance <= 0f || c.GetComponentInParent<FoamWall>() != null ||
                        c.GetComponentInParent<PlayerController>() != null) continue;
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
            velocity = (point + Vector3.up * (wallHeight * 0.4f) - spawnPosition).normalized * 12f;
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
                if (hits[i].collider.GetComponentInParent<FoamWall>() != null) continue;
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
