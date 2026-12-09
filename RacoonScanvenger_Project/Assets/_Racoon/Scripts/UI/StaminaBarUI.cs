using Racoon.Player;
using UnityEngine;
using UnityEngine.UI;

namespace Racoon.UI
{
    /// <summary>
    /// Barra de estamina. Dos usos:
    ///  - HUD en pantalla: deja 'target' vacío y activa 'bindToLocalPlayer'.
    ///  - Barra sobre la cabeza (Canvas World Space dentro del prefab): asigna 'target' y activa 'faceCamera'.
    /// La estamina es una NetworkVariable, así que también puedes ver la del rival.
    /// </summary>
    public class StaminaBarUI : MonoBehaviour
    {
        [SerializeField] PlayerController target;
        [SerializeField] bool bindToLocalPlayer = true;

        [Header("Visual")]
        [Tooltip("Image con Image Type = Filled.")]
        [SerializeField] Image fill;
        [SerializeField] Color fullColor = new(0.35f, 0.85f, 0.35f);
        [SerializeField] Color emptyColor = new(0.9f, 0.3f, 0.2f);
        [Tooltip("Color mientras está agotado (solo visible en tu propia barra).")]
        [SerializeField] Color exhaustedColor = new(0.5f, 0.5f, 0.5f);
        [SerializeField] float fillSmoothing = 12f;

        [Header("Ocultar cuando está llena (opcional)")]
        [SerializeField] CanvasGroup canvasGroup;
        [SerializeField] bool hideWhenFull = false;
        [SerializeField] float fadeSpeed = 4f;

        [Header("World Space")]
        [SerializeField] bool faceCamera = false;

        [Header("Aviso de «sin estamina»")]
        [Tooltip("Al intentar golpear o hacer dash sin estamina, la barra parpadea de este color y da un saltito.")]
        [SerializeField] Color refusedColor = new(1f, 0.15f, 0.1f);
        [SerializeField, Min(0.05f)] float refusedFlashTime = 0.35f;
        [SerializeField, Range(0f, 0.5f)] float refusedPunchScale = 0.18f;

        float displayedValue = 1f;
        PlayerController subscribed;
        float refusedFlash;
        Vector3 baseScale = Vector3.one;
        bool baseScaleCaptured;

        void Subscribe()
        {
            if (subscribed == target) return;
            if (subscribed != null) subscribed.StaminaRefused -= OnStaminaRefused;
            subscribed = target;
            if (subscribed != null) subscribed.StaminaRefused += OnStaminaRefused;
        }

        void OnStaminaRefused() => refusedFlash = 1f;

        void OnEnable()
        {
            if (target == null && bindToLocalPlayer)
            {
                if (PlayerController.Local != null) target = PlayerController.Local;
                else PlayerController.LocalPlayerSpawned += OnLocalPlayerSpawned;
            }
        }

        void OnDisable()
        {
            PlayerController.LocalPlayerSpawned -= OnLocalPlayerSpawned;
            if (subscribed != null) subscribed.StaminaRefused -= OnStaminaRefused;
            subscribed = null;
            refusedFlash = 0f;
            if (baseScaleCaptured) transform.localScale = baseScale;
        }

        void OnLocalPlayerSpawned(PlayerController player)
        {
            target = player;
            PlayerController.LocalPlayerSpawned -= OnLocalPlayerSpawned;
        }

        void Update()
        {
            Subscribe();
            if (!baseScaleCaptured)
            {
                baseScale = transform.localScale;
                baseScaleCaptured = true;
            }

            float value = target != null && target.IsSpawned ? target.StaminaNormalized : 1f;
            displayedValue = Mathf.Lerp(displayedValue, value, 1f - Mathf.Exp(-fillSmoothing * Time.deltaTime));

            // Parpadeo (3 pulsos que se apagan) y saltito de escala al rechazar una acción.
            refusedFlash = Mathf.MoveTowards(refusedFlash, 0f, Time.unscaledDeltaTime / refusedFlashTime);
            float blink = refusedFlash > 0f ? refusedFlash * (0.5f + 0.5f * Mathf.Cos((1f - refusedFlash) * Mathf.PI * 6f)) : 0f;
            transform.localScale = baseScale * (1f + refusedPunchScale * refusedFlash * refusedFlash);

            if (fill != null)
            {
                fill.fillAmount = displayedValue;
                bool exhausted = target != null && target.IsOwner && target.IsExhausted;
                Color color = exhausted ? exhaustedColor : Color.Lerp(emptyColor, fullColor, displayedValue);
                fill.color = Color.Lerp(color, refusedColor, blink);
            }

            if (canvasGroup != null)
            {
                float targetAlpha = target == null || (hideWhenFull && value >= 0.999f && refusedFlash <= 0f) ? 0f : 1f;
                if (refusedFlash > 0f && target != null) canvasGroup.alpha = 1f;
                canvasGroup.alpha = Mathf.MoveTowards(canvasGroup.alpha, targetAlpha, fadeSpeed * Time.deltaTime);
            }
        }

        void LateUpdate()
        {
            if (faceCamera && Camera.main != null)
                transform.rotation = Camera.main.transform.rotation;
        }
    }
}
