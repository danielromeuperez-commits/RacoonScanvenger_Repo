using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TMPro;

public class LoadingScreen : MonoBehaviour
{
    [Header("Config UI")]
    [Tooltip("Imagen del círculo con Image Type = Filled y Fill Method = Radial 360")]
    [SerializeField] private Image loadingIcon;

    [Tooltip("Panel o Canvas de la pantalla de carga")]
    [SerializeField] private GameObject loadingScreen;

    [Tooltip("Texto donde se mostrarán los consejos o frases de carga")]
    [SerializeField] private TextMeshProUGUI tipText;

    [Header("Lista de textos")]
    [SerializeField]
    private List<string> loadingTips = new List<string>();

    [Tooltip("Cambiar cada X segundos automáticamente")]
    [SerializeField] private float tipInterval = 2.5f;

    [Tooltip("Si es true, elige un texto aleatorio; si es false, recorre la lista en orden")]
    [SerializeField] private bool randomTips = true;

    [Header("Time Management")]
    [Tooltip("Duración total en segundos antes de pasar a la siguiente escena")]
    [SerializeField] private float loadTime = 3f;

    [Header("Rotación y ritmo por intervalos")]
    [SerializeField] private float fastSpinSpeed = -540f;
    [SerializeField] private float slowSpinSpeed = -110f;
    [SerializeField] private float rhythmInterval = 0.55f;

    [Header("Llenar y vaciar el arco (Fill)")]
    [SerializeField, Range(0f, 1f)] private float minFill = 0.12f;
    [SerializeField, Range(0f, 1f)] private float maxFill = 0.85f;
    [SerializeField] private float fillCycleSpeed = 1.6f;

    private Coroutine activeRoutine;
    private int currentTipIndex = -1;
    private float tipTimer = 0f;
    private bool isLoadingActive = false;

    private void Awake()
    {
        DontDestroyOnLoad(gameObject);
        SetLoadingActive(false);

        if (loadingIcon != null)
        {
            loadingIcon.fillAmount = minFill;
            loadingIcon.rectTransform.localEulerAngles = Vector3.zero;
        }
    }

    public void StartLoad(string sceneToLoad)
    {
        if (string.IsNullOrWhiteSpace(sceneToLoad))
            return;

        if (activeRoutine != null)
            StopCoroutine(activeRoutine);

        activeRoutine = StartCoroutine(LoadRoutine(sceneToLoad));
    }

    private IEnumerator LoadRoutine(string sceneToLoad)
    {
        isLoadingActive = true;
        SetLoadingActive(true);
        ShowNextTip();

        if (loadingIcon != null)
        {
            loadingIcon.gameObject.SetActive(true);
            loadingIcon.enabled = true;
            loadingIcon.fillAmount = minFill;
            loadingIcon.rectTransform.localEulerAngles = Vector3.zero;
        }

        float duration = Mathf.Max(0.01f, loadTime);
        float elapsed = 0f;
        float rhythmTimer = 0f;
        float fillPhase = 0f;
        bool fastPhase = true;

        while (elapsed < duration)
        {
            SetLoadingActive(true);

            float dt = Time.unscaledDeltaTime;
            elapsed += dt;
            rhythmTimer += dt;
            tipTimer += dt;

            // Cambio automático cada X segundos
            if (tipInterval > 0f && tipTimer >= tipInterval)
            {
                ShowNextTip();
            }

            // Cambio manual al pulsar E (teclado) o A (mando Xbox)
            if (InteractPressedThisFrame())
            {
                ShowNextTip();
            }

            if (rhythmTimer >= rhythmInterval)
            {
                rhythmTimer -= rhythmInterval;
                fastPhase = !fastPhase;
            }

            float currentSpin = fastPhase ? fastSpinSpeed : slowSpinSpeed;

            fillPhase += dt * fillCycleSpeed;
            float pingPong = Mathf.PingPong(fillPhase, 1f);
            float smoothArc = Mathf.SmoothStep(0f, 1f, pingPong);

            if (loadingIcon != null)
            {
                loadingIcon.fillAmount = Mathf.Lerp(minFill, maxFill, smoothArc);
                loadingIcon.rectTransform.Rotate(0f, 0f, currentSpin * dt);
            }

            yield return null;
        }

        isLoadingActive = false;

        if (SceneTransitionManager.Instance != null)
        {
            SceneTransitionManager.Instance.LoadSceneWithDiagonalWipe(sceneToLoad);
        }
        else
        {
            SceneManager.LoadSceneAsync(sceneToLoad);
        }

        activeRoutine = null;
    }

    private bool InteractPressedThisFrame()
    {
        if (!isLoadingActive)
            return false;

        bool ePressed = Keyboard.current != null &&
                        Keyboard.current.eKey.wasPressedThisFrame;

        // En Unity Input System, buttonSouth equivale al botón A de mando Xbox
        bool aPressed = Gamepad.current != null &&
                        Gamepad.current.buttonSouth.wasPressedThisFrame;

        return ePressed || aPressed;
    }

    private void ShowNextTip()
    {
        tipTimer = 0f;

        if (tipText == null || loadingTips == null || loadingTips.Count == 0)
            return;

        if (loadingTips.Count == 1)
        {
            currentTipIndex = 0;
            tipText.text = loadingTips[0];
            return;
        }

        if (randomTips)
        {
            int nextIndex = currentTipIndex;
            while (nextIndex == currentTipIndex)
            {
                nextIndex = Random.Range(0, loadingTips.Count);
            }
            currentTipIndex = nextIndex;
        }
        else
        {
            currentTipIndex = (currentTipIndex + 1) % loadingTips.Count;
        }

        tipText.text = loadingTips[currentTipIndex];
    }

    private void SetLoadingActive(bool active)
    {
        if (loadingScreen == null)
            return;

        if (loadingScreen.activeSelf != active)
            loadingScreen.SetActive(active);

        Canvas targetCanvas = loadingScreen.GetComponent<Canvas>();
        if (targetCanvas == null)
            targetCanvas = loadingScreen.GetComponentInParent<Canvas>(true);

        if (targetCanvas != null && active)
            targetCanvas.enabled = true;

        CanvasGroup group = loadingScreen.GetComponent<CanvasGroup>();
        if (group != null && active)
        {
            group.alpha = 1f;
            group.interactable = false;
            group.blocksRaycasts = true;
        }
    }
}