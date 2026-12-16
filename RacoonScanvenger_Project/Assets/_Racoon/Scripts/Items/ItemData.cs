using Racoon.Feedback;
using Racoon.Player;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Definición de un objeto (estilo Mario Kart). Todos los objetos usan este mismo SO:
    /// lo que hace cada uno se elige en el desplegable "Effect" (ver ItemEffect).
    /// </summary>
    [CreateAssetMenu(menuName = "Racoon/Items/Item Data", fileName = "ITEM_New")]
    public class ItemData : ScriptableObject
    {
        public string displayName;
        public Sprite icon;
        [Tooltip("Modelo que se ve en la mano cuando está equipado (opcional). Si es un prefab de red " +
                 "(p. ej. PF_BananaTrap), PlayerItemHandler le quita física, colliders y scripts: solo queda la malla.")]
        public GameObject heldVisualPrefab;

        [Tooltip("Dónde va el modelo equipado. false = en el punto de objetos del jugador (ItemHoldPoint, flotando a su " +
                 "espalda). true = pegado al propio jugador en Held Offset (p. ej. el extintor, bajo el brazo y apuntando " +
                 "adelante: así la espuma sale de su boquilla).")]
        public bool heldOnBody;
        [Tooltip("Posición (m) y giro (grados) del modelo: respecto al punto de objetos, o al jugador si Held On Body " +
                 "(+Z delante, +Y arriba, +X a su derecha).")]
        public Vector3 heldOffset;
        public Vector3 heldEuler;
        [Tooltip("Balanceo en reposo de este objeto (1 = el normal). El extintor apenas se mueve: si no, la boquilla bailaba.")]
        [Range(0f, 1f)] public float heldSway = 1f;

        [Tooltip("Al gastarse, su modelo cae al suelo y se queda tirado (la lata de la bebida, el extintor vacío). Solo visual.")]
        public bool leaveOnFloorWhenSpent;

        [Tooltip("Color del objeto: destello al pararse la ruleta del HUD.")]
        public Color rarityColor = Color.white;

        [Header("Reparto en las Item Box")]
        [Tooltip("Probabilidad relativa de salir para quien va PRIMERO en puntos.")]
        [Min(0f)] public float boxWeightLeader = 1f;
        [Tooltip("Probabilidad relativa de salir para quien va ÚLTIMO en puntos. Entre medias se interpola.")]
        [Min(0f)] public float boxWeightLast = 1f;
        [Tooltip("Solo sale si quien abre la caja va al menos este tanto por detrás del líder en puntos " +
                 "(0,5 = tiene la mitad o menos de los puntos del primero). 0 = sale siempre. Antifas: solo con mucha desventaja.")]
        [Range(0f, 1f)] public float boxMinBehindLeader = 0f;
        [Tooltip("Solo sale si quien abre la caja tiene al menos estos puntos MENOS que el líder (puntos que tendría si " +
                 "vendiera). 0 = sin mínimo. Antifas: 250.")]
        [Min(0)] public int boxMinPointsBehindLeader = 0;
        [Tooltip("Solo sale a quien va ÚLTIMO en puntos (nadie tiene menos que él). Antifas.")]
        public bool boxOnlyForLast;
        [Tooltip("Solo puede haber uno en toda la partida: no sale si ya hay otro en algún inventario o en uso. Palomitas.")]
        public bool boxOnePerMatch;

        [Tooltip("Qué hace el objeto al usarse.")]
        [SerializeReference, SubclassSelector] ItemEffect effect;

        [Header("Sonido (pendiente: arrastra los clips cuando los haya)")]
        [Tooltip("SFX al USAR este objeto. Lo oyen todos, sale del jugador. " +
                 "Plátano: «fiu» de lanzamiento. Bebida energética: lata que se abre «pssst» + trago.")]
        public SfxCue useSfx = new();

        public ItemEffect Effect => effect;

        /// <summary>Si ahora se puede usar (ver ItemEffect.CanUse). En el dueño y en el servidor.</summary>
        public bool CanUse(PlayerController user) => effect == null || effect.CanUse(user);

        /// <summary>Peso en las Item Box según la posición: 0 = va primero, 1 = va último.</summary>
        public float BoxWeight(float positionFromLeader) =>
            Mathf.Lerp(boxWeightLeader, boxWeightLast, Mathf.Clamp01(positionFromLeader));

        /// <summary>
        /// Peso en las Item Box sabiendo también cuánto va por detrás del líder
        /// (<paramref name="behindLeader"/>: 0 = va igual o primero, 1 = tiene 0 puntos y el líder alguno).
        /// </summary>
        public float BoxWeight(float positionFromLeader, float behindLeader) =>
            boxMinBehindLeader > 0f && behindLeader < boxMinBehindLeader ? 0f : BoxWeight(positionFromLeader);

        /// <summary>
        /// Igual, con las reglas absolutas: <paramref name="pointsBehindLeader"/> = puntos que le saca el líder;
        /// <paramref name="isLast"/> = nadie tiene menos puntos que él (y hay rivales).
        /// </summary>
        public float BoxWeight(float positionFromLeader, float behindLeader, int pointsBehindLeader, bool isLast)
        {
            if (boxMinPointsBehindLeader > 0 && pointsBehindLeader < boxMinPointsBehindLeader) return 0f;
            if (boxOnlyForLast && !isLast) return 0f;
            return BoxWeight(positionFromLeader, behindLeader);
        }

        /// <summary>
        /// Se ejecuta SOLO en el servidor cuando el jugador usa el objeto.
        /// <paramref name="dropBehind"/>: lo ha soltado hacia atrás (stick hacia atrás mientras apuntaba).
        /// </summary>
        public void ServerUse(PlayerController user, bool dropBehind = false)
        {
            if (effect == null)
            {
                Racoon.GameLog.Log($"{user.name} ha usado {displayName} (sin efecto)");
                return;
            }

            effect.ServerUse(user, this, dropBehind);
        }

        /// <summary>Igual, lanzándolo a un punto elegido con Apuntar.</summary>
        public void ServerUseAt(PlayerController user, Vector3 target)
        {
            if (effect == null)
            {
                ServerUse(user);
                return;
            }

            effect.ServerUseAt(user, this, target);
        }
    }
}
