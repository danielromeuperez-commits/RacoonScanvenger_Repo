using System;
using Racoon.Player;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Tomate (Tomaca). Sale en línea recta (sin gravedad) a la altura del pecho. Un toque = autoapuntado al rival más
    /// cercano dentro de <see cref="maxAimRange"/> (adelantándose a donde estará); mantener = apuntar a mano (el punto
    /// solo marca la dirección: sigue recto hasta chocar o recorrer su distancia máxima). Si da a un rival, le mancha
    /// la pantalla (TomatoProjectile → TomatoSplatOverlay).
    /// </summary>
    [Serializable]
    public class TomatoEffect : ItemEffect
    {
        [Tooltip("PF_TomatoProjectile (NetworkObject + TomatoProjectile).")]
        [SerializeField] NetworkObject tomatoPrefab;

        [Tooltip("Distancia delante del jugador donde aparece el tomate.")]
        [SerializeField] float spawnForwardDistance = 0.7f;

        [Tooltip("Altura desde la que sale (y a la que vuela: va recto). Por debajo de lo alto del mapache (~0,8 m) para darle.")]
        [SerializeField] float spawnHeight = 0.5f;

        [Tooltip("Velocidad del tomate (m/s).")]
        [SerializeField, Min(1f)] float speed = 16f;

        [Header("Apuntar (gatillo + stick)")]
        [Tooltip("Radio del círculo de apuntado y alcance del autoapuntado al toque (metros). " +
                 "El tomate sigue volando más allá hasta su distancia máxima (TomatoProjectile.maxDistance).")]
        [SerializeField, Min(1f)] float maxAimRange = 10f;

        public override float MaxAimRange => maxAimRange;

        // Va recto: el arco de apuntado se dibuja sin gravedad.
        public override float ThrowGravityScale => 0f;

        public override void ServerUse(PlayerController user, ItemData item) => ServerUse(user, item, false);

        public override void ServerUse(PlayerController user, ItemData item, bool dropBehind)
        {
            if (user == null) return;
            TryGetThrow(user, false, out Vector3 spawnPosition, out Vector3 velocity);
            Launch(user, spawnPosition, velocity);
        }

        public override void ServerUseAt(PlayerController user, ItemData item, Vector3 target)
        {
            if (user == null) return;
            TryGetThrowAt(user, target, out Vector3 spawnPosition, out Vector3 velocity);
            Launch(user, spawnPosition, velocity);
        }

        void Launch(PlayerController user, Vector3 spawnPosition, Vector3 velocity)
        {
            if (!NetworkManager.Singleton.IsServer || tomatoPrefab == null) return;

            NetworkObject tomato = UnityEngine.Object.Instantiate(tomatoPrefab, spawnPosition, Quaternion.LookRotation(velocity));
            tomato.Spawn();

            if (tomato.TryGetComponent(out TomatoProjectile projectile))
                projectile.ServerLaunch(user, velocity);
        }

        // Lo usan el servidor (para lanzarlo) y PlayerItemHandler (para dibujar la línea): siempre coinciden.
        public override bool TryGetThrow(PlayerController user, bool dropBehind, out Vector3 spawnPosition, out Vector3 velocity)
        {
            Vector3 forward = Forward(user);
            spawnPosition = user.transform.position + forward * spawnForwardDistance + Vector3.up * spawnHeight;
            velocity = forward * speed;
            return true;
        }

        public override bool TryGetThrowAt(PlayerController user, Vector3 target, out Vector3 spawnPosition, out Vector3 velocity)
        {
            Vector3 offset = Vector3.ProjectOnPlane(target - user.transform.position, Vector3.up);
            Vector3 direction = offset.sqrMagnitude > 0.0001f ? offset.normalized : Forward(user);
            spawnPosition = user.transform.position + direction * spawnForwardDistance + Vector3.up * spawnHeight;
            velocity = direction * speed;
            return true;
        }

        // Para que el autoapuntado se adelante al rival.
        public override bool TryGetFlightTime(PlayerController user, Vector3 target, out float flightTime)
        {
            float distance = Vector3.ProjectOnPlane(target - user.transform.position, Vector3.up).magnitude;
            flightTime = Mathf.Max(0f, distance - spawnForwardDistance) / speed;
            return true;
        }

        static Vector3 Forward(PlayerController user)
        {
            Vector3 forward = Vector3.ProjectOnPlane(user.transform.forward, Vector3.up).normalized;
            return forward.sqrMagnitude < 0.0001f ? Vector3.forward : forward;
        }
    }
}
