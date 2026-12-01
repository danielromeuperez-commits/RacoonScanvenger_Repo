using System;
using Racoon.Player;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Chile: invulnerable unos segundos (puñetazos, plátanos, palomitas, tomates y nubes de hongo no le afectan; ver
    /// PlayerController.ServerApplyChili). No se puede tomar otro hasta que se acabe. Se ve con ItemStatusAura (el jugador
    /// se tiñe de rojo y le sale vapor por las orejas, hacia los lados).
    /// </summary>
    [Serializable]
    public class ChiliEffect : ItemEffect
    {
        [Tooltip("Segundos de invulnerabilidad.")]
        [SerializeField, Min(0.5f)] float duration = 5f;

        [Tooltip("PF_ItemStatusAura (NetworkObject + ItemStatusAura).")]
        [SerializeField] NetworkObject auraPrefab;

        public override bool CanUse(PlayerController user) => user != null && !user.IsChiliActive;

        public override void ServerUse(PlayerController user, ItemData item)
        {
            if (!NetworkManager.Singleton.IsServer || user == null) return;
            user.ServerApplyChili(duration);
            ItemStatusAura.ServerShow(auraPrefab, user, ItemStatusAura.Kind.Chili);
        }
    }
}
