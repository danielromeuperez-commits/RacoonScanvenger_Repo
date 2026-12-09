using Unity.Netcode;
using UnityEngine;

namespace Racoon.Gameplay
{
    /// <summary>
    /// Un personaje seleccionable: lo que se ve en la selección y el prefab de red que se spawnea.
    /// </summary>
    [CreateAssetMenu(menuName = "Racoon/Players/Character Definition", fileName = "CHAR_New")]
    public class PlayerCharacterDefinition : ScriptableObject
    {
        [Tooltip("Nombre interno (logs y respaldo si no hay nameKey). En pantalla se usa DisplayName.")]
        public string displayName;
        [Tooltip("Clave de Resources/Localization (p. ej. character.racoon) para el nombre que se ve en pantalla.")]
        public string nameKey;
        public Sprite portrait;
        [Tooltip("Prefab del jugador (con NetworkObject). Debe estar en la Network Prefabs List del NetworkManager.")]
        public NetworkObject prefab;
        [Tooltip("Bloqueado: sale en la selección oscurecido y con el candado, y no se puede confirmar.")]
        public bool locked;

        /// <summary>Nombre en el idioma actual (displayName si no tiene nameKey).</summary>
        public string DisplayName =>
            string.IsNullOrEmpty(nameKey) ? displayName : Racoon.UI.Localization.Loc.T(nameKey);
    }
}
