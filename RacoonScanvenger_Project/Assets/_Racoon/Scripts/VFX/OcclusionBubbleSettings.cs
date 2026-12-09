using UnityEngine;

namespace Racoon.VFX
{
    /// <summary>
    /// Ajustes de la «pompa de visión» (OcclusionBubbles) y de la silueta de los jugadores tapados (OccludedSilhouette).
    /// El asset está en Assets/_Racoon/Settings/Resources/OcclusionBubbleSettings: ahí se eligen las capas que se recortan.
    /// </summary>
    [CreateAssetMenu(menuName = "Racoon/Pompa de visión (ajustes)", fileName = "OcclusionBubbleSettings")]
    public class OcclusionBubbleSettings : ScriptableObject
    {
        [Tooltip("Capas de los objetos que se recortan al tapar a un jugador. Lo que no esté aquí (los jugadores, la UI...) " +
                 "no se recorta nunca. Sirve para materiales FlatKit Stylized Surface y URP Lit (a estos se les pone la " +
                 "copia SH_Racoon_LitPompa al empezar, se ven igual).")]
        public LayerMask includedLayers = 1;

        [Header("Forma (muebles grandes: círculo en pantalla)")]
        [Tooltip("Radio del círculo alrededor del jugador (m, a su distancia).")]
        [Min(0.1f)] public float radius = 0.85f;
        [Tooltip("Ancho del borde con tramado (m), centrado en el radio. Más ancho = más suave.")]
        [Min(0f)] public float edge = 0.35f;
        [Tooltip("Solo recorta lo que está al menos así de delante del jugador según la cámara (m). 0 = todo lo que tiene delante.")]
        [Min(0f)] public float frontMargin = 0f;
        [Tooltip("Centro de la pompa sobre los pies del jugador (m).")]
        public float chestHeight = 0.45f;
        [Tooltip("Columna del cuerpo del jugador (m de radio en pantalla): dentro, se recorta todo lo que tenga delante.")]
        [Min(0.05f)] public float bodyRadius = 0.35f;
        [Tooltip("Fuera de esa columna, lo que esté a su LADO solo se recorta si está claramente delante de él (medido en " +
                 "el suelo): hace falta adelantarse hasta esto (m) en el borde de la pompa. Así un módulo pegado a su " +
                 "lado no se transparenta. Más alto = recorta menos a los lados.")]
        [Min(0f)] public float sideMargin = 0.8f;

        [Header("Apertura")]
        [Tooltip("La pompa solo se abre cuando algo tapa de verdad al jugador. Segundos en abrirse / cerrarse.")]
        [Min(0.01f)] public float openTime = 0.18f;
        [Min(0.01f)] public float closeTime = 0.3f;
        [Tooltip("Segundos que sigue abierta después de dejar de taparle (para que no parpadee en los bordes).")]
        [Min(0f)] public float closeDelay = 0.25f;
        [Tooltip("Grosor de la línea cámara-jugador con la que se mira si algo le tapa (m).")]
        [Min(0f)] public float occlusionProbeRadius = 0.25f;

        [Header("Objetos pequeños (se desvanecen enteros)")]
        [Tooltip("Los objetos de las capas de la pompa que no pasan de este tamaño (m, lo más largo de su caja) no se " +
                 "recortan a trozos: se desvanecen enteros (productos de las estanterías, etc.).")]
        [Min(0f)] public float smallPropSize = 0.6f;
        [Tooltip("Cuánto se desvanecen (1 = desaparecen del todo).")]
        [Range(0.1f, 1f)] public float propMaxFade = 0.85f;
        [Tooltip("Segundos en desvanecerse / volver.")]
        [Min(0.01f)] public float propFadeTime = 0.18f;

        [Header("Objetos")]
        [Tooltip("Cada cuántos segundos se buscan objetos nuevos (los que aparecen en partida). 0 = solo al cargar la escena.")]
        [Min(0f)] public float rescanInterval = 3f;
        [Tooltip("SH_Racoon_LitPompa: la copia de URP Lit con la pompa (no cambiar).")]
        public Shader litBubbleShader;
        [Tooltip("SH_Racoon_UnlitPompa: la copia de URP Unlit con la pompa (no cambiar).")]
        public Shader unlitBubbleShader;
    }
}
