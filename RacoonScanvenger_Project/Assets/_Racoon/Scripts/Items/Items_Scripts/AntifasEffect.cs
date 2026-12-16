using System;
using Racoon.Player;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Antifas (gafas/antifaz de ladrón). Solo sale en las Item Box a quien va último y al menos 250 puntos por detrás del líder
    /// (ItemData.boxMinPointsBehindLeader / boxOnlyForLast). Al usarlo te vuelves invisible unos segundos (AntifasCloak); si mientras dura
    /// vuelves a pulsar el botón de objeto con un rival cerca, le robas parte de sus puntos totales (los ya vendidos) y reapareces.
    /// </summary>
    [Serializable]
    public class AntifasEffect : ItemEffect
    {
        [Tooltip("PF_AntifasCloak (NetworkObject + AntifasCloak). Radio y porcentaje del robo van en el prefab.")]
        [SerializeField] NetworkObject cloakPrefab;

        [Tooltip("Segundos de invisibilidad (diseño: 3-5).")]
        [SerializeField, Range(1f, 10f)] float duration = 4f;

        public override bool CanUse(PlayerController user) => user != null && !AntifasCloak.IsCloaked(user);

        public override void ServerUse(PlayerController user, ItemData item)
        {
            if (!NetworkManager.Singleton.IsServer || user == null || cloakPrefab == null) return;
            if (AntifasCloak.IsCloaked(user)) return;

            NetworkObject cloak = UnityEngine.Object.Instantiate(cloakPrefab, user.transform.position, Quaternion.identity);
            // Del dueño del jugador: así su máquina puede pedir el robo (AntifasCloak.StealRpc).
            cloak.SpawnWithOwnership(user.OwnerClientId);

            if (cloak.TryGetComponent(out AntifasCloak antifas))
                antifas.ServerStart(user, duration);
            else
                cloak.Despawn(true);
        }
    }
}
