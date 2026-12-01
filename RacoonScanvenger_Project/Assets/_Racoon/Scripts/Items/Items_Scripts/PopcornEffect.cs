using System;
using Racoon.Player;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Bolsa de palomitas (patata caliente). Se coge de la Item Box como cualquier objeto y no pasa nada hasta que se
    /// USA: entonces empieza la cuenta atrás (la lleva PopcornBomb, a la espalda de quien la tiene) y el objeto se queda
    /// en el inventario. La única forma de librarse es darle un puñetazo a un rival, que se la queda con el tiempo que
    /// quede (la mecha NO se reinicia al pasarla). Si llega a 0, explota encima de quien la tenga.
    /// </summary>
    [Serializable]
    public class PopcornEffect : ItemEffect
    {
        [Tooltip("PF_PopcornBomb (NetworkObject + PopcornBomb).")]
        [SerializeField] NetworkObject bombPrefab;

        [Tooltip("Segundos desde que se usa hasta que explota (en total: pasarla no la reinicia).")]
        [SerializeField, Min(1f)] float fuseTime = 20f;

        // Ya encendida: el botón no hace nada (hay que pasarla pegando).
        public override bool CanUse(PlayerController user) => !PopcornBomb.IsArmedOn(user);

        // Encendida se queda en la mano (no se gasta al usarla).
        public override bool ConsumeOnUse => false;

        public override void ServerUse(PlayerController user, ItemData item)
        {
            if (!NetworkManager.Singleton.IsServer || user == null || bombPrefab == null || PopcornBomb.IsArmedOn(user)) return;
            if (!user.Inventory.Contains(item)) return;

            NetworkObject bomb = UnityEngine.Object.Instantiate(bombPrefab, user.transform.position, Quaternion.identity);
            bomb.Spawn();

            if (bomb.TryGetComponent(out PopcornBomb popcorn))
                popcorn.ServerStart(user, item, fuseTime);
            else
                bomb.Despawn(true);
        }
    }
}
