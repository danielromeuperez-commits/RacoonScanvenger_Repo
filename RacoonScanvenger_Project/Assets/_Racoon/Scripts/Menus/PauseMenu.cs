using Racoon;
using Racoon.Cameras;
using Racoon.Network;
using Racoon.Player;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using Unity.Netcode;
using UnityEngine.SceneManagement;

public class PauseMenu : MonoBehaviour
{
    [Header("UI")]
    [SerializeField] GameObject pausePanel;

    [Header("Menú principal")]
    [SerializeField] GameObject pausedText;
    [SerializeField] GameObject resumeButton;
    [SerializeField] GameObject optionsButton;
    [SerializeField] GameObject mainMenuButton;

    [Header("Opciones")]
    [SerializeField] GameObject optionsPanel;

    [Header("Pantalla")]
    [SerializeField] TMP_Text displayModeButtonText;

    bool isPaused;
    // En partidas locales (todo en este PC) la pausa congela el juego de verdad: Time.timeScale = 0 y el reloj de
    // partida (GameClock) parado. En online solo se bloquean los controles del jugador local.
    bool frozeTime;

    public static bool IsPaused { get; private set; }

    void Start()
    {
        if (pausePanel != null)
            pausePanel.SetActive(false);

        if (optionsPanel != null)
            optionsPanel.SetActive(false);

        SetMainMenuObjects(true);

        isPaused = false;
        IsPaused = false;
        Racoon.Feedback.Vibration.Haptics.Paused = false;

        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;

        RefreshDisplayModeText();
        // Opciones de vibración del mando (botones creados debajo del de pantalla).
        Racoon.UI.HapticsOptionsUI.Attach(displayModeButtonText);
    }

    void Update()
    {
        bool pausePressed = Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
        bool backPressed = false;

        // Cualquier mando conectado puede pausar (Start) y volver atrás (B / Círculo) dentro del menú.
        foreach (Gamepad pad in Gamepad.all)
        {
            if (pad.startButton.wasPressedThisFrame) pausePressed = true;
            if (pad.buttonEast.wasPressedThisFrame) backPressed = true;
        }

        if (!isPaused)
        {
            if (pausePressed && CanPause())
                Pause();
            return;
        }

        if (!pausePressed && !backPressed)
            return;

        // Si estamos en Opciones, volvemos al menú de pausa.
        if (optionsPanel != null && optionsPanel.activeSelf)
        {
            CloseOptions();
            return;
        }

        // En el menú principal de pausa: Esc / Start / B vuelven al juego.
        Resume();
    }

    static bool CanPause()
    {
        // Sin jugador todavía (lobby, cuenta atrás de conexión) o con la partida acabada no hay nada que pausar.
        if (PlayerController.Local == null)
            return false;

        MatchTimer timer = FindAnyObjectByType<MatchTimer>();
        return timer == null || !timer.IsFinished;
    }

    // ============================================================
    // PAUSA
    // ============================================================

    public void Pause()
    {
        if (isPaused)
            return;

        isPaused = true;
        IsPaused = true;
        // Mando: se corta la vibración del juego (los menús siguen vibrando al navegar).
        Racoon.Feedback.Vibration.Haptics.Paused = true;

        if (pausePanel != null)
            pausePanel.SetActive(true);

        SetMainMenuObjects(true);

        if (optionsPanel != null)
            optionsPanel.SetActive(false);

        // Bloqueamos los controles de los jugadores de este PC (sin pisar lo que haya decidido la partida).
        PlayerController.SetLocalInputPaused(true);

        if (GameSession.IsLocalMatch)
        {
            CameraFX.CancelHitstop();
            Time.timeScale = 0f;
            GameClock.SetPaused(true);
            frozeTime = true;
        }

        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;

        SelectButton(resumeButton);
    }

    // ============================================================
    // RESUME
    // ============================================================

    public void Resume()
    {
        if (!isPaused)
            return;

        isPaused = false;
        IsPaused = false;
        Racoon.Feedback.Vibration.Haptics.Paused = false;

        if (pausePanel != null)
            pausePanel.SetActive(false);

        SetMainMenuObjects(true);

        if (optionsPanel != null)
            optionsPanel.SetActive(false);

        UnfreezeTime();
        PlayerController.SetLocalInputPaused(false);

        // Confined (no Locked): el apuntado con ratón necesita la posición real del cursor.
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Confined;

        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(null);
    }

    void UnfreezeTime()
    {
        if (!frozeTime)
            return;

        frozeTime = false;
        Time.timeScale = 1f;
        GameClock.SetPaused(false);
    }

    // ============================================================
    // OPTIONS
    // ============================================================

    public void OpenOptions()
    {
        SetMainMenuObjects(false);

        if (optionsPanel != null)
            optionsPanel.SetActive(true);

        RefreshDisplayModeText();

        if (optionsPanel != null)
        {
            var firstButton = optionsPanel.GetComponentInChildren<UnityEngine.UI.Selectable>();
            if (firstButton != null) SelectButton(firstButton.gameObject);
        }
    }

    public void CloseOptions()
    {
        if (optionsPanel != null)
            optionsPanel.SetActive(false);

        SetMainMenuObjects(true);
        SelectButton(optionsButton);
    }

    // ============================================================
    // PANTALLA COMPLETA / VENTANA
    // ============================================================

    public void ToggleDisplayMode()
    {
        if (Screen.fullScreen)
        {
            Screen.fullScreenMode =
                FullScreenMode.Windowed;
        }
        else
        {
            Screen.fullScreenMode =
                FullScreenMode.FullScreenWindow;
        }

        RefreshDisplayModeText();
    }

    void OnEnable() => Racoon.UI.Localization.Loc.Changed += RefreshDisplayModeText;
    void OnDisable() => Racoon.UI.Localization.Loc.Changed -= RefreshDisplayModeText;

    void OnDestroy()
    {
        // Si se sale de la escena con el juego en pausa, nada se queda congelado.
        if (isPaused)
        {
            UnfreezeTime();
            PlayerController.SetLocalInputPaused(false);
            Racoon.Feedback.Vibration.Haptics.Paused = false;
        }
        IsPaused = false;
    }

    void RefreshDisplayModeText()
    {
        if (displayModeButtonText == null)
            return;

        if (Screen.fullScreen)
        {
            displayModeButtonText.text =
                Racoon.UI.Localization.Loc.T("options.display.windowed");
        }
        else
        {
            displayModeButtonText.text =
                Racoon.UI.Localization.Loc.T("options.display.fullscreen");
        }
    }

    // ============================================================
    // MAIN MENU
    // ============================================================

    public void ReturnToMainMenu()
    {
        UnfreezeTime();
        Time.timeScale = 1f;
        PlayerController.SetLocalInputPaused(false);
        isPaused = false;
        IsPaused = false;

        // Cerramos correctamente la sesión de red antes
        // de abandonar la escena de juego.
        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.Shutdown();
        }

        Racoon.Feedback.Vibration.Haptics.Paused = false;

        SceneManager.LoadScene(
            "SCN_MainMenu"
        );
    }

    // ============================================================
    // OBJETOS DEL MENÚ PRINCIPAL DE PAUSA
    // ============================================================

    void SetMainMenuObjects(bool active)
    {
        if (pausedText != null)
            pausedText.SetActive(active);

        if (resumeButton != null)
            resumeButton.SetActive(active);

        if (optionsButton != null)
            optionsButton.SetActive(active);

        if (mainMenuButton != null)
            mainMenuButton.SetActive(active);
    }

    static void SelectButton(GameObject button)
    {
        // Navegación con mando: sin un botón seleccionado el stick no mueve nada en el menú.
        if (button == null || !button.activeInHierarchy || EventSystem.current == null)
            return;

        EventSystem.current.SetSelectedGameObject(null);
        EventSystem.current.SetSelectedGameObject(button);
    }
}
