using System;
using Racoon.Player;
using Unity.Netcode;

namespace Racoon.Items
{
    /// <summary>
    /// Hongo. Se lanza en arco igual que el plátano (mismo apuntado: toque = autoapuntado, mantener = a mano) y al
    /// tocar el suelo o a un jugador revienta en una nube tóxica (MushroomCloud). Quien esté dentro tiene los controles
    /// de movimiento invertidos mientras siga dentro y unos segundos más. A quien lo lanza no le afecta.
    /// El prefab va en el campo heredado «Banana Prefab»: PF_MushroomBomb.
    /// </summary>
    [Serializable]
    public class MushroomEffect : BananaEffect
    {
        protected override void OnLaunched(NetworkObject thrown, PlayerController user)
        {
            if (thrown.TryGetComponent(out MushroomCloud cloud))
                cloud.ServerSetThrower(user);
        }
    }
}
