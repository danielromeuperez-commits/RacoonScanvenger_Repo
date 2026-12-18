using Racoon.Items;
using Racoon.Player;
using UnityEngine;
using UnityEngine.UI;

namespace Racoon.UI
{
    /// <summary>
    /// Manómetro del extintor: el reloj de presión del propio extintor, en grande, a la izquierda de la cabeza del jugador
    /// (la bolsa va a la derecha). La aguja y el arco de color marcan la espuma que queda
    /// (PlayerController.FoamRemaining); las muescas marcan cuartos del depósito.
    /// Sale mientras lleva el extintor EQUIPADO y se va al guardarlo o gastarlo.
    ///
    /// Montaje: raíz de PF_HUD_NivelEspuma (Canvas Screen Space - Camera). Lo crea PlayerItemHandler la primera vez que
    /// se equipa (ItemEffect.OwnerHudPrefab del ITEM_Extinguisher) y le pasa el jugador (IItemHud.Bind). Solo la persona
    /// que lo lleva. Arte en Photoshop (sprites Manometro_*); las animaciones van en su Animator:
    ///   Visible (bool): entra / sale.   Shot (trigger): culatazo al empezar a rociar.   Low (bool): queda poca, parpadea.
    /// Aquí solo se colocan, se gira la aguja y se rellena el arco.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class FoamGaugeUI : MonoBehaviour, IItemHud
    {
        static readonly int VisibleId = Animator.StringToHash("Visible");
        static readonly int ShotId = Animator.StringToHash("Shot");
        static readonly int LowId = Animator.StringToHash("Low");

        [Header("Piezas")]
        [Tooltip("Grupo que sigue al jugador (lo que anima el Animator va dentro).")]
        public RectTransform group;
        public Animator animator;
        [Tooltip("Filled Radial 360, origen abajo, en el sentido de las agujas: el arco de 270° de la esfera.")]
        public Image fill;
        [Tooltip("Aguja: gira alrededor de su pivote (el centro de la esfera).")]
        public RectTransform needle;
        [Tooltip("Muescas (opcionales): se reparten solas a lo largo del arco, a partes iguales.")]
        public RectTransform[] notches = new RectTransform[0];

        [Header("Arco")]
        [Tooltip("Ángulo de la aguja con el depósito vacío y lleno (grados, 0 = arriba, positivo = a la izquierda).")]
        [SerializeField] float emptyAngle = 135f;
        [SerializeField] float fullAngle = -135f;
        [Tooltip("Parte del círculo que ocupa el arco (270° = 0,75) y dónde empieza el relleno (con origen abajo, el hueco " +
                 "de abajo es 45° = 0,125).")]
        [SerializeField] float arcFraction = 0.75f;
        [SerializeField] float arcStart = 0.125f;

        [Header("Colores del arco")]
        // Saturados: sobre la esfera crema el celeste pastel apenas se veía.
        [SerializeField] Color fullColor = new(0.05f, 0.62f, 1f);
        [SerializeField] Color lowColor = new(1f, 0.2f, 0.32f);
        [Tooltip("Por debajo de esta parte del depósito el arco se pone rojo y el manómetro late.")]
        [SerializeField, Range(0f, 1f)] float lowLevel = 0.25f;
        [Tooltip("Segundos sin gastar para que la siguiente rociada vuelva a dar culatazo.")]
        [SerializeField] float burstGap = 0.35f;

        [Header("Posición")]
        [Tooltip("Altura de la cabeza sobre los pies (m).")]
        [SerializeField] float headHeight = 0.55f;
        [Tooltip("Desplazamiento en pantalla desde la cabeza (px a 2560×1440): a su izquierda (la bolsa va a la derecha).")]
        [SerializeField] Vector2 offset = new(-135f, -98f);
        [SerializeField] float screenMargin = 90f;
        [SerializeField] float needleSmoothing = 12f;

        PlayerController controller;
        PlayerInventory inventory;
        Canvas canvas;
        float shown = 1f, lastRemaining = -1f, needleWobble, lastSpendTime = -99f;
        bool layered;

        public void Bind(PlayerController player)
        {
            controller = player;
            inventory = player != null ? player.GetComponent<PlayerInventory>() : null;
            if (player != null) CanvasLayering.DetachFrom(transform, player.gameObject);
            lastRemaining = player != null ? player.FoamRemaining : -1f;
            shown = Mathf.Max(0f, lastRemaining);
        }

        void Awake()
        {
            canvas = GetComponent<Canvas>();
            if (animator != null) animator.SetBool(VisibleId, false);
        }

        void LateUpdate()
        {
            if (controller == null)
            {
                Destroy(gameObject);
                return;
            }

            FoamExtinguisherEffect extinguisher = inventory != null && inventory.EquippedItem != null
                ? inventory.EquippedItem.Effect as FoamExtinguisherEffect
                : null;
            bool visible = extinguisher != null && controller.IsLocalHuman && !controller.IsHiddenInVent &&
                           !controller.IsItemRecoveryRequired;
            if (animator != null) animator.SetBool(VisibleId, visible);
            if (extinguisher == null) return;

            if (!layered && canvas != null && canvas.worldCamera != null)
            {
                CanvasLayering.BringToFront(canvas);
                layered = true;
            }

            float remaining = controller.FoamRemaining;
            // Empieza a rociar: culatazo y la aguja baja con un meneo (mientras sigue rociando, solo tiembla).
            if (lastRemaining >= 0f && remaining < lastRemaining - 0.001f)
            {
                if (Time.time - lastSpendTime > burstGap)
                {
                    if (animator != null) animator.SetTrigger(ShotId);
                    needleWobble = 1f;
                }
                else needleWobble = Mathf.Max(needleWobble, 0.45f);
                lastSpendTime = Time.time;
            }
            lastRemaining = remaining;

            float dt = Time.deltaTime;
            shown = Mathf.Lerp(shown, remaining, 1f - Mathf.Exp(-needleSmoothing * dt));
            needleWobble = Mathf.MoveTowards(needleWobble, 0f, dt / 0.6f);

            bool low = remaining <= lowLevel + 0.001f;
            if (animator != null) animator.SetBool(LowId, low);

            if (fill != null)
            {
                fill.fillAmount = arcStart + arcFraction * Mathf.Clamp01(shown);
                fill.color = Color.Lerp(lowColor, fullColor, Mathf.InverseLerp(lowLevel, lowLevel + 0.2f, shown));
            }
            if (needle != null)
            {
                float wobble = needleWobble * Mathf.Sin(Time.time * 32f) * 14f * needleWobble;
                needle.localRotation = Quaternion.Euler(0f, 0f, Mathf.Lerp(emptyAngle, fullAngle, Mathf.Clamp01(shown)) + wobble);
            }
            PlaceNotches();
            Follow();
        }

        // Muescas repartidas a partes iguales (con 3, en los cuartos).
        void PlaceNotches()
        {
            for (int i = 0; i < notches.Length; i++)
            {
                if (notches[i] == null) continue;
                float level = (i + 1f) / (notches.Length + 1f);
                notches[i].localRotation = Quaternion.Euler(0f, 0f, Mathf.Lerp(emptyAngle, fullAngle, level));
            }
        }

        void Follow()
        {
            if (group == null || canvas == null) return;
            Camera cam = canvas.worldCamera != null ? canvas.worldCamera : Camera.main;
            if (cam == null) return;
            if (canvas.worldCamera == null) canvas.worldCamera = cam;
            Vector3 screen = cam.WorldToScreenPoint(controller.transform.position + Vector3.up * headHeight);
            if (screen.z < 0f) return;
            float scale = Mathf.Max(canvas.scaleFactor, 0.0001f);
            Rect pixels = cam.pixelRect;
            Vector2 local = (new Vector2(screen.x, screen.y) - pixels.center) / scale;
            Vector2 half = pixels.size * 0.5f / scale;
            Vector2 target = local + offset;
            group.anchoredPosition = new Vector2(
                Mathf.Clamp(target.x, -half.x + screenMargin, half.x - screenMargin),
                Mathf.Clamp(target.y, -half.y + screenMargin, half.y - screenMargin));
        }
    }
}
