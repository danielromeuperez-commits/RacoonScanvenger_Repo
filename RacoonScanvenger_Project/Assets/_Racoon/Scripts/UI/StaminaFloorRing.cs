using Racoon.Player;
using Racoon.VFX;
using UnityEngine;

namespace Racoon.UI
{
    /// <summary>
    /// Estamina del jugador local como anillo en el suelo, a sus pies. Usa las mismas piezas que los demás anillos de los
    /// pies (mecha de las palomitas, hongo): FlatPiece + FlatMeshes.Arc con M_VFX_ToonFlat, a la misma altura (3 cm) y sin
    /// girar con la cámara. Más pequeño que ellos para que se lean a la vez, uno dentro del otro.
    /// Colores pastel: el del jugador aclarado; pista y estela aún más claras; contorno de la tinta del HUD.
    ///  - Estela clara: aguanta un momento lo que se acaba de gastar y luego lo alcanza.
    ///  - Estamina baja: parpadea en claro y late. Agotado: gris claro y tiembla. Sin estamina al intentar algo: destello rosa.
    ///  - Recarga completa: destello y rebote. Bebida energética: cambia de color a saltos.
    /// Prefab PF_VFX_StaminaRing. Lo crea y lo ata PlayerStatusUI (PF_HUD_EstadoJugador); se destruye solo con el jugador.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class StaminaFloorRing : MonoBehaviour
    {
        [Tooltip("M_VFX_ToonFlat, el de los anillos de las palomitas y del hongo.")]
        [SerializeField] Material flatMaterial;

        [Header("Forma")]
        [Tooltip("Radio (m). Hongo 0,7; palomitas 0,85.")]
        [SerializeField, Min(0.1f)] float radius = 0.5f;
        [Tooltip("Medio grosor de la cinta (m). Hongo 0,07.")]
        [SerializeField, Min(0.01f)] float halfWidth = 0.055f;
        [Tooltip("Altura sobre los pies (m): la misma que los otros anillos.")]
        [SerializeField] float heightOffset = 0.03f;

        [Header("Color")]
        [Tooltip("Cuánto se aclara el color del jugador hacia el blanco (pastel).")]
        [SerializeField, Range(0f, 1f)] float pastel = 0.35f;
        [SerializeField] float fillSmoothing = 12f;
        [Range(0f, 1f)] [SerializeField] float lowStamina = 0.25f;
        [SerializeField] Color exhaustedColor = new(0.78f, 0.78f, 0.84f);
        [SerializeField] Color refusedColor = new(1f, 0.55f, 0.6f);
        [SerializeField] Color outlineColor = new(0.294f, 0.263f, 0.4f);
        [Tooltip("Color hasta que el HUD le da puesto al jugador.")]
        [SerializeField] Color fallbackColor = new(0.65f, 0.9f, 0.8f);

        static readonly Color[] EnergyColors =
        {
            new Color32(0xFF, 0x9C, 0xA4, 0xFF), new Color32(0xFF, 0xC8, 0x8E, 0xFF), new Color32(0xFF, 0xEC, 0x99, 0xFF),
            new Color32(0x9C, 0xE6, 0xB8, 0xFF), new Color32(0x99, 0xD8, 0xFA, 0xFF), new Color32(0xB9, 0xA8, 0xFA, 0xFF),
        };

        PlayerController player;
        FlatPiece track, trail, fill;
        Color playerColor;
        bool colored;
        float nextColorTry;

        float shown = 1f, target = 1f, trailValue = 1f, trailHold, appear;
        float refillStart = -10f, emptyStart = -10f, refusedStart = -10f;

        public void Bind(PlayerController controller)
        {
            if (player != null) player.StaminaRefused -= OnRefused;
            player = controller;
            if (player != null && isActiveAndEnabled) player.StaminaRefused += OnRefused;
        }

        void Awake()
        {
            playerColor = fallbackColor;
            if (flatMaterial == null) return;
            Mesh arc = FlatMeshes.Arc(1f, 0f, 360f, halfWidth / radius, 0f, 64);
            // Mismo orden que la mecha de las palomitas: pista detrás, luego estela, el relleno encima
            track = new FlatPiece("StaminaTrack", transform, arc, flatMaterial, 0);
            trail = new FlatPiece("StaminaTrail", transform, arc, flatMaterial, 1);
            fill = new FlatPiece("StaminaFill", transform, arc, flatMaterial, 2);
        }

        void OnEnable()
        {
            if (player != null) player.StaminaRefused += OnRefused;
        }

        void OnDisable()
        {
            if (player != null) player.StaminaRefused -= OnRefused;
            SetVisible(false, false);
        }

        void OnRefused() => refusedStart = Time.time;

        void LateUpdate()
        {
            if (player == null)
            {
                Destroy(gameObject);
                return;
            }
            if (fill == null) return;

            float time = Time.time, dt = Time.deltaTime;
            bool show = player.IsSpawned && player.IsLocalHuman && player.gameObject.activeInHierarchy;
            appear = Mathf.MoveTowards(appear, show ? 1f : 0f, dt / 0.25f);
            if (appear <= 0f)
            {
                SetVisible(false, false);
                return;
            }

            // Se repregunta siempre: el HUD puede cambiar el color después (colores de personaje, orden en local)
            if (time >= nextColorTry)
            {
                nextColorTry = time + 0.5f;
                if (PlayerHudColor.TryGet(player, out Color c)) { playerColor = c; colored = true; }
            }

            // Datos
            float value = Mathf.Clamp01(player.StaminaNormalized);
            if (value >= 0.999f && target < 0.98f) refillStart = time;
            if (value <= 0.001f && target > 0.01f) emptyStart = time;
            target = value;
            shown = Mathf.Lerp(shown, target, 1f - Mathf.Exp(-fillSmoothing * dt));
            if (shown >= trailValue)
            {
                trailValue = shown;
                trailHold = time + 0.35f;
            }
            else if (time >= trailHold) trailValue = Mathf.Lerp(trailValue, shown, 1f - Mathf.Exp(-9f * dt));

            // Colores (todo pastel)
            float refill = (time - refillStart) / 0.45f;
            float refused = 1f - Mathf.Clamp01((time - refusedStart) / 0.4f);
            bool low = target < lowStamina;
            bool blink = low && Mathf.FloorToInt(time / 0.175f) % 2 == 1;
            Color color;
            if (player.IsEnergyDrinkActive) color = EnergyColors[Mathf.FloorToInt(time / 0.07f) % EnergyColors.Length];
            else if (player.IsOwner && player.IsExhausted) color = exhaustedColor;
            else color = Color.Lerp(playerColor, Color.white, pastel);
            color = Color.Lerp(color, refusedColor, refused * (0.5f + 0.5f * Mathf.Cos(refused * Mathf.PI * 6f)));
            float flash = blink ? 0.6f : refill < 1f ? 1f - refill : 0f;
            Color fillColor = Color.Lerp(color, Color.white, flash);
            Color tip = Color.Lerp(fillColor, Color.white, 0.25f);
            Color trackColor = Color.Lerp(color, Color.white, 0.72f);

            fill.Colors(fillColor, tip, outlineColor);
            fill.Window(Mathf.Max(shown, 0.0001f), 0f);
            bool trailOn = trailValue - shown > 0.002f;
            trail.Colors(Color.white, Color.white, outlineColor);
            trail.Window(trailValue, 0f);
            track.Colors(trackColor, trackColor, outlineColor);
            SetVisible(true, trailOn);

            // Escala: aparición con rebote, rebote al recargar, latido con poca estamina, saltito al rechazar
            float scale = FlatFx.OutBack(appear, 1.70158f);
            if (refill < 1f) scale *= 1f + 0.1f * Mathf.Sin(refill * Mathf.PI) * (1f - refill);
            else if (low) scale *= 1f + 0.04f * (0.5f - 0.5f * Mathf.Cos(time * Mathf.PI * 4f));
            scale *= 1f + 0.12f * refused * refused;

            // A los pies, sin girar (como los otros anillos); tiembla al vaciarse
            Vector3 feet = player.transform.position + Vector3.up * heightOffset;
            float shake = 1f - Mathf.Clamp01((time - emptyStart) / 0.45f);
            if (shake > 0f) feet += Vector3.right * (0.06f * Mathf.Sin(shake * 50f) * shake);
            transform.SetPositionAndRotation(feet, Quaternion.identity);
            Vector3 size = Vector3.one * (radius * scale);
            fill.Transform.localScale = size;
            trail.Transform.localScale = size;
            track.Transform.localScale = size;
            // Un pelín por debajo, como la pista de la mecha, para que no se peleen
            fill.Transform.localPosition = Vector3.zero;
            trail.Transform.localPosition = Vector3.down * 0.0025f;
            track.Transform.localPosition = Vector3.down * 0.005f;
        }

        void SetVisible(bool on, bool trailOn)
        {
            if (fill == null) return;
            fill.Visible = on;
            track.Visible = on;
            trail.Visible = on && trailOn;
        }
    }
}
