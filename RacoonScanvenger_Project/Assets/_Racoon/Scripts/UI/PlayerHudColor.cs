using Racoon.Gameplay;
using Racoon.Player;
using Racoon.UI.HUD;
using UnityEngine;

namespace Racoon.UI
{
    /// <summary>
    /// Color de un jugador tal y como lo pinta el HUD de la partida: el de HUDPlayerColors (P1 / P2, con su tono pastel)
    /// según el puesto que le da MatchStandings. Para que los avisos junto al jugador usen los mismos colores que el HUD.
    /// El color puede cambiar después (el HUD asigna los de cada personaje, o cambia el orden al entrar más
    /// jugadores en local): quien lo use debe volver a preguntarlo de vez en cuando, no quedarse con el primero.
    /// </summary>
    public static class PlayerHudColor
    {
        /// <summary>false si aún no hay HUD o el jugador aún no tiene puesto (vuelve a intentarlo más tarde).</summary>
        static HUDPlayerColors colors;
        static MatchStandings standings;

        public static bool TryGet(PlayerController player, out Color color)
        {
            color = Color.white;
            if (player == null) return false;
            var loot = player.GetComponent<PlayerLoot>();
            if (loot == null || !loot.IsSpawned) return false;
            if (!colors) colors = Object.FindFirstObjectByType<HUDPlayerColors>(FindObjectsInactive.Include);
            if (!standings) standings = Object.FindFirstObjectByType<MatchStandings>();

            // Puesto: el de MatchStandings; si no hay tabla (o aún no lo tiene), el mismo orden que usa ella
            int index = -1;
            if (standings != null && standings.Players != null)
                for (int i = 0; i < standings.Players.Count; i++)
                    if (standings.Players[i].Loot == loot) { index = i; break; }
            if (index < 0)
            {
                index = 0;
                foreach (var other in Object.FindObjectsByType<PlayerLoot>(FindObjectsSortMode.None))
                {
                    if (other == loot || !other.IsSpawned) continue;
                    int owner = other.OwnerClientId.CompareTo(loot.OwnerClientId);
                    if (owner < 0 || (owner == 0 && other.NetworkObjectId < loot.NetworkObjectId)) index++;
                }
            }
            color = colors ? colors.Get(index + 1) : Fallback[Mathf.Clamp(index, 0, 3)];
            return true;
        }

        static readonly Color[] Fallback =
        {
            new Color32(0x39, 0x5C, 0xF5, 0xFF), new Color32(0xF5, 0x3F, 0x39, 0xFF),
            new Color32(0x3C, 0xC2, 0x5B, 0xFF), new Color32(0xF5, 0xB8, 0x2E, 0xFF),
        };
    }
}
