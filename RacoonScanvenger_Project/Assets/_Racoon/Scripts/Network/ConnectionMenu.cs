using Racoon.Gameplay;
using Racoon.Network;
using Racoon.Player;
using Racoon.UI;
using Racoon.UI.Localization;
using System.Collections;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Menú de conexión y selección de personaje.
/// </summary>
public class ConnectionMenu : MonoBehaviour
{
    enum Page
    {
        Mode,
        Local,
        Online
    }

    [Header("Menú completo")]
    [SerializeField] GameObject connectionMenu;

    [Header("Red (se buscan solas si están vacías)")]
    [SerializeField] NetworkTestMenu networkTestMenu;
    [SerializeField] CharacterLobbyManager characterLobbyManager;

    // ============================================================
    // LOCAL
    // ============================================================

    [Header("Local")]
    [SerializeField] TMP_InputField ipInputField;
    [SerializeField] GameObject waitingPlayerText;
    [SerializeField] TMP_Text hostIPAddressText;
    [SerializeField] TMP_Text playerCountText;

    // ============================================================
    // ONLINE
    // ============================================================

    [Header("Online (opcional)")]
    [SerializeField] TMP_InputField joinCodeInputField;

    [Tooltip("Texto WAITING FOR PLAYER... del OnlinePanel.")]
    [SerializeField] GameObject onlineWaitingPlayerText;

    [Tooltip("Texto donde se muestra el código generado por Relay.")]
    [SerializeField] TMP_Text onlineSessionCodeText;

    [Tooltip("Texto PLAYERS: 1/2 del OnlinePanel.")]
    [SerializeField] TMP_Text onlinePlayerCountText;

    // ============================================================
    // ESPERA
    // ============================================================

    [Header("Espera (opcional)")]
    [SerializeField] GameObject waitingPanel;
    [SerializeField] TMP_Text waitingTitleText;
    [SerializeField] TMP_Text sessionCodeText;
    [SerializeField] GameObject copyCodeButton;

    // ============================================================
    // SELECCIÓN DE PERSONAJE
    // ============================================================

    [Header("Selección de personaje")]
    [SerializeField] GameObject characterSelectionPanel;
    [SerializeField] TMP_Text characterNameText;
    [SerializeField] Image characterPortraitImage;
    [SerializeField] TMP_Text readyStatusText;

    [Tooltip("Opcional: aro del retrato, se tiñe con el color del personaje.")]
    [SerializeField] Image characterRingImage;

    [Tooltip("Opcional: color de cada personaje del roster, en el mismo orden.")]
    [SerializeField] Color[] characterColors;

    [SerializeField] TMP_Text localReadyText;
    [SerializeField] TMP_Text rivalReadyText;

    [Header("Botones de personaje")]
    [SerializeField] Button previousCharacterButton;
    [SerializeField] Button nextCharacterButton;
    [SerializeField] Button readyButton;

    [Header("Visor 3D y rival (se buscan solos por nombre si están vacíos)")]
    [Tooltip("RawImage del visor del personaje propio (RAW_Preview dentro de IMG_CharacterPortrait).")]
    [SerializeField] RawImage localPreviewImage;
    [Tooltip("RawImage del visor del rival (RAW_Preview dentro de IMG_RivalPortrait).")]
    [SerializeField] RawImage rivalPreviewImage;
    [SerializeField] Image rivalPortraitImage;
    [SerializeField] TMP_Text rivalNameText;

    [Header("Buscador de partidas online (se buscan solos por nombre si están vacíos)")]
    [SerializeField] Button searchSessionsButton;
    [SerializeField] Button[] sessionRowButtons;

    // ============================================================
    // PANELES
    // ============================================================

    [Header("Paneles")]
    [SerializeField] GameObject modeSelectionPanel;
    [SerializeField] GameObject localPanel;
    [SerializeField] GameObject onlinePanel;

    [Header("Gameplay UI")]
    [SerializeField] GameObject gameplayUI;

    [Header("Cuenta atrás")]
    [SerializeField] MatchCountdownUI countdownUI;

    // ============================================================
    // MENSAJES
    // ============================================================

    [Header("Mensajes (opcional)")]
    [SerializeField] TMP_Text statusText;

    // ============================================================
    // ESCENAS
    // ============================================================

    [Header("Escenas")]
    [SerializeField] string mainMenuSceneName = "SCN_MainMenu";

    Page page = Page.Mode;

    GameObject shownPanel;

    bool gameplayStarted;
    bool wasConnected;

    string dismissedStatus;

    [Header("Navegación")]
    [Tooltip("Cuánto hay que mover el stick para activar la navegación con mando.")]
    [SerializeField, Range(0.1f, 1f)] float gamepadDeadzone = 0.35f;

    CanvasGroup menuCanvasGroup;

    bool navigationMode;

    CharacterPreviewStage localPreview;
    // Candado (PF_HUD_Connection_Menu > IMG_CharacterPortrait > IMG_Candado): personaje ya confirmado por el rival.
    Animator takenLockAnimator;
    static readonly int LockedId = Animator.StringToHash("Locked");
    static readonly Color TakenShade = new(0.32f, 0.3f, 0.38f, 1f);
    CharacterPreviewStage rivalPreview;
    TMP_Text onlineWaitingLabel;
    string onlineWaitingDefaultText;
    bool searchRequested;

    // ============================================================
    // PARTIDA LOCAL (singleplayer y multijugador en una pantalla)
    // ============================================================
    // Se monta en el LocalPanel de siempre (ya no hay LAN): BTN_HostLocal cambia el número de jugadores y
    // BTN_JoinLocal empieza. La selección de personaje usa el CharacterSelectionPanel, por turnos, sin red.

    enum LocalStep
    {
        None,
        Setup,       // número de jugadores (y, en multijugador local, cada persona se une con su mando/teclado)
        Characters,  // cada persona elige personaje por turnos
    }

    LocalStep localStep;
    bool localStarting;
    readonly System.Collections.Generic.List<InputDevice> joinedDevices = new();
    readonly System.Collections.Generic.List<int> localPicks = new();
    int localBrowse;
    System.IDisposable joinListener;

    Button hostLocalButton;
    Button joinLocalButton;
    TMP_Text localTitleText;

    // Singleplayer: 1 o 2 personas, sin IA y con reloj. Usa la preparación del modo entrenamiento.
    static bool IsSingleplayer => GameSession.IsSingleplayer;
    // Entrenamiento: como el multijugador local (cada persona se une con su dispositivo) pero de 1 a 2, sin IA ni reloj.
    static bool IsTraining => GameSession.IsTraining;
    int LocalHumans => IsSingleplayer ? GameSession.SingleplayerPlayers : IsTraining ? GameSession.TrainingPlayers : GameSession.PlayerCount;
    // Plazas de la preparación (dispositivos que se pueden unir).
    int SetupSlots => LocalHumans;

    // ============================================================
    // INICIO
    // ============================================================

    void Start()
    {
        if (networkTestMenu == null)
        {
            networkTestMenu = FindFirstObjectByType<NetworkTestMenu>();
        }

        if (gameplayUI != null)
            gameplayUI.SetActive(false);

        if (networkTestMenu == null)
        {
            Debug.LogError(
                "ConnectionMenu: no hay NetworkTestMenu en la escena (va en el NetworkManager).",
                this
            );
        }

        AutoWireExtras();

        SetMenuVisible(true);
        SetLocalWaitingUI(false);
        SetupNavigationCanvasGroup();

        // Viene de «Singleplayer» del menú principal o de «volver a la selección» tras una partida local.
        if (GameSession.IsLocalMatch) EnterLocalSetup();

        Refresh();
        SetMouseMode();
    }

    void OnDestroy() => StopJoinListener();

    void Update()
    {
        UpdateSimultaneousInput();
        Refresh();
        HandleInputMode();
        HandleBackInput();
    }

    void LateUpdate()
    {
        // Selección simultánea: cada persona maneja lo suyo con su dispositivo; la navegación de UI (que respondería a
        // cualquier mando) no selecciona nada, para que el «Submit» de un mando no pulse el LISTO del otro.
        if (!gameplayStarted && SimultaneousPick && EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
            return;
        }

        if (!navigationMode &&
            EventSystem.current != null &&
            EventSystem.current.currentSelectedGameObject != null)
        {
            GameObject selected = EventSystem.current.currentSelectedGameObject;

            if (selected.GetComponent<TMP_InputField>() != null)
                return;

            EventSystem.current.SetSelectedGameObject(null);
        }
    }

    // ============================================================
    // VISOR 3D, RIVAL Y BUSCADOR: ENGANCHE
    // ============================================================

    // Los elementos están en PF_HUD_Connection_Menu; se buscan por nombre para no tener que tocar las escenas.
    void AutoWireExtras()
    {
        Transform selection = characterSelectionPanel != null ? characterSelectionPanel.transform : null;
        Transform online = onlinePanel != null ? onlinePanel.transform : null;

        if (localPreviewImage == null) localPreviewImage = FindIn<RawImage>(selection, "IMG_CharacterPortrait/RAW_Preview");
        if (rivalPreviewImage == null) rivalPreviewImage = FindIn<RawImage>(selection, "IMG_RivalPortrait/RAW_Preview");
        if (rivalPortraitImage == null) rivalPortraitImage = FindIn<Image>(selection, "IMG_RivalPortrait");
        if (rivalNameText == null) rivalNameText = FindIn<TMP_Text>(selection, "TXT_RivalName");
        takenLockAnimator = FindIn<Animator>(selection, "IMG_CharacterPortrait/IMG_Candado");

        // Cada visor con su capa y su peana para que no se vean el uno al otro.
        localPreview = SetupPreview(localPreviewImage, 30, new Vector3(-20f, -500f, 0f));
        rivalPreview = SetupPreview(rivalPreviewImage, 31, new Vector3(20f, -500f, 0f));

        // ◄ ► LISTO: en algunas escenas (SCN_Level_Lightning) van enlazados directamente al CharacterLobbyManager, que
        // solo sirve en online. Se pasan por este menú, que decide: lobby de red (online) o selección local por turnos.
        RouteToMenu(previousCharacterButton, PreviousCharacter);
        RouteToMenu(nextCharacterButton, NextCharacter);
        RouteToMenu(readyButton, ReadyCharacter);

        Transform local = localPanel != null ? localPanel.transform : null;
        hostLocalButton = FindIn<Button>(local, "BTN_HostLocal");
        joinLocalButton = FindIn<Button>(local, "BTN_JoinLocal");
        localTitleText = FindIn<TMP_Text>(local, "TXT_LocalTitle");

        if (searchSessionsButton == null) searchSessionsButton = FindIn<Button>(online, "BTN_SearchOnline");
        if (sessionRowButtons == null || sessionRowButtons.Length == 0)
        {
            var rows = new System.Collections.Generic.List<Button>();
            for (int i = 0; ; i++)
            {
                Button row = FindIn<Button>(online, $"BTN_SessionRow_{i}");
                if (row == null) break;
                rows.Add(row);
            }
            sessionRowButtons = rows.ToArray();
        }

        if (searchSessionsButton != null) searchSessionsButton.onClick.AddListener(SearchOnlineGames);
        for (int i = 0; i < sessionRowButtons.Length; i++)
        {
            int index = i;
            if (sessionRowButtons[i] != null) sessionRowButtons[i].onClick.AddListener(() => JoinFoundGame(index));
        }

        if (onlineWaitingPlayerText != null)
        {
            onlineWaitingLabel = onlineWaitingPlayerText.GetComponent<TMP_Text>();
            if (onlineWaitingLabel != null) onlineWaitingDefaultText = Loc.T("lobby.waitingplayer");
        }
    }

    static void RouteToMenu(Button button, UnityEngine.Events.UnityAction action)
    {
        if (button == null) return;
        // Las llamadas del inspector se apagan (no se borran) y queda solo la del menú.
        for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
            button.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
        button.onClick.RemoveListener(action);
        button.onClick.AddListener(action);
    }

    static T FindIn<T>(Transform root, string path) where T : Component
    {
        if (root == null) return null;
        Transform t = root.Find(path);
        return t != null ? t.GetComponent<T>() : null;
    }

    static CharacterPreviewStage SetupPreview(RawImage image, int layer, Vector3 stagePosition)
    {
        if (image == null) return null;
        if (!image.TryGetComponent(out CharacterPreviewStage stage))
            stage = image.gameObject.AddComponent<CharacterPreviewStage>();
        // La peana se monta al mostrar el personaje: aquí aún se pueden fijar capa y posición.
        stage.Layer = layer;
        stage.StagePosition = stagePosition;
        return stage;
    }

    // ============================================================
    // NAVEGACIÓN RATÓN / TECLADO / MANDO
    // ============================================================

    void SetupNavigationCanvasGroup()
    {
        GameObject menuRoot = connectionMenu != null ? connectionMenu : gameObject;

        menuCanvasGroup = menuRoot.GetComponent<CanvasGroup>();

        if (menuCanvasGroup == null)
        {
            menuCanvasGroup = menuRoot.AddComponent<CanvasGroup>();
        }

        menuCanvasGroup.alpha = 1f;
        menuCanvasGroup.interactable = true;
        menuCanvasGroup.blocksRaycasts = true;
    }

    void HandleInputMode()
    {
        // Jugando, el menú solo está oculto (canvas apagado, botones vivos): cambiar aquí a navegación seleccionaba su
        // primer botón y el A de Interactuar lo pulsaba (sonido de botón), y el ratón volvía a enseñar el cursor.
        if (gameplayStarted) return;

        if (MouseUsedThisFrame())
        {
            SetMouseMode();
            return;
        }

        if (GamepadUsedThisFrame())
        {
            SetNavigationMode();
            return;
        }

        if (KeyboardNavigationUsedThisFrame())
        {
            SetNavigationMode();
        }
    }

    bool MouseUsedThisFrame()
    {
        if (Mouse.current == null) return false;

        bool moved = Mouse.current.delta.ReadValue().sqrMagnitude > 0.01f;
        bool clicked = Mouse.current.leftButton.wasPressedThisFrame ||
                       Mouse.current.rightButton.wasPressedThisFrame ||
                       Mouse.current.middleButton.wasPressedThisFrame;
        bool scrolled = Mouse.current.scroll.ReadValue().sqrMagnitude > 0.01f;

        return moved || clicked || scrolled;
    }

    bool GamepadUsedThisFrame()
    {
        if (Gamepad.current == null) return false;

        Vector2 leftStick = Gamepad.current.leftStick.ReadValue();
        Vector2 dpad = Gamepad.current.dpad.ReadValue();

        bool stickMoved = leftStick.sqrMagnitude > gamepadDeadzone * gamepadDeadzone;
        bool dpadMoved = dpad.sqrMagnitude > 0.01f;
        bool buttonPressed = Gamepad.current.buttonSouth.wasPressedThisFrame ||
                             Gamepad.current.buttonEast.wasPressedThisFrame;

        return stickMoved || dpadMoved || buttonPressed;
    }

    bool KeyboardNavigationUsedThisFrame()
    {
        if (Keyboard.current == null) return false;

        return Keyboard.current.upArrowKey.wasPressedThisFrame ||
               Keyboard.current.downArrowKey.wasPressedThisFrame ||
               Keyboard.current.leftArrowKey.wasPressedThisFrame ||
               Keyboard.current.rightArrowKey.wasPressedThisFrame;
    }

    void SetMouseMode()
    {
        navigationMode = false;
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;

        if (menuCanvasGroup != null)
        {
            menuCanvasGroup.blocksRaycasts = true;
        }

        if (EventSystem.current != null)
        {
            GameObject selected = EventSystem.current.currentSelectedGameObject;
            if (selected == null || selected.GetComponent<TMP_InputField>() == null)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }
        }
    }

    void SetNavigationMode()
    {
        navigationMode = true;
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.None;

        if (menuCanvasGroup != null)
        {
            menuCanvasGroup.blocksRaycasts = false;
        }

        if (EventSystem.current == null) return;
        if (EventSystem.current.currentSelectedGameObject != null) return;
        if (SimultaneousPick) return;

        GameObject currentPanel = shownPanel != null ? shownPanel : modeSelectionPanel;
        SelectFirstButton(currentPanel);
    }

    // ============================================================
    // VOLVER ATRÁS
    // ============================================================

    void HandleBackInput()
    {
        bool keyboardBack = Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
        bool controllerBack = Gamepad.current != null && Gamepad.current.buttonEast.wasPressedThisFrame;

        if (!keyboardBack && !controllerBack) return;
        if (gameplayStarted) return;
        if (simBackFrame == Time.frameCount) return;

        // Selección simultánea: el «atrás» de cada dispositivo lo lleva UpdateSimultaneousInput (deja de estar listo o
        // vuelve). Solo el Escape de un teclado que no juega vuelve directamente.
        if (SimultaneousPick)
        {
            if (keyboardBack && !joinedDevices.Contains(Keyboard.current) && !localStarting) LocalBack();
            return;
        }

        if (localStep != LocalStep.None)
        {
            if (!localStarting) LocalBack();
            return;
        }

        NetworkManager manager = NetworkManager.Singleton;
        CharacterLobbyManager lobby = Lobby;

        bool listening = manager != null && manager.IsListening;
        bool selecting = listening && lobby != null && lobby.IsSpawned && lobby.CharacterSelectionActive;

        if (selecting)
        {
            if (page == Page.Online) ReturnFromOnline();
            else ReturnFromLocal();
            return;
        }

        if (page == Page.Local) { ReturnFromLocal(); return; }
        if (page == Page.Online) { ReturnFromOnline(); return; }
        if (page == Page.Mode) { BackToMainMenu(); }
    }

    CharacterLobbyManager Lobby =>
        characterLobbyManager != null ? characterLobbyManager : CharacterLobbyManager.Current;

    public void OpenMainSelection()
    {
        // Los BTN_Back del LocalPanel y de la selección de personaje: en la partida local, un paso atrás.
        if (localStep != LocalStep.None)
        {
            if (!localStarting) LocalBack();
            return;
        }

        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        OpenPage(Page.Mode);
    }

    /// <summary>BTN_Local: multijugador local en una pantalla (sustituye a la antigua partida por LAN).</summary>
    public void OpenLocal()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        GameSession.SetMode(GameSession.GameMode.LocalShared);
        EnterLocalSetup();
        OpenPage(Page.Local);
    }

    public void OpenOnline()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        GameSession.SetMode(GameSession.GameMode.Online);
        OpenPage(Page.Online);
    }

    // ============================================================
    // PARTIDA LOCAL: PASOS
    // ============================================================

    void EnterLocalSetup()
    {
        page = Page.Local;
        localStep = LocalStep.Setup;
        localStarting = false;
        localPicks.Clear();
        joinedDevices.Clear();

        // Revancha: los mismos mandos de la partida anterior; si no, quien ha navegado el menú es P1.
        foreach (GameSession.LocalSlot slot in GameSession.Slots)
            if (!slot.isAI && slot.device != null && slot.device.added) TryJoin(slot.device);
        if (joinedDevices.Count == 0) TryJoin(InputDeviceTracker.LastUsedDevice ?? (InputDevice)Keyboard.current);
        StartJoinListener();
    }

    void LeaveLocal()
    {
        StopJoinListener();
        localStep = LocalStep.None;
        localStarting = false;
        localPicks.Clear();
        joinedDevices.Clear();
    }

    void LocalBack()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);

        if (localStep == LocalStep.Characters)
        {
            // Deshace el último personaje elegido; con ninguno, vuelve a la preparación.
            if (localPicks.Count > 0)
            {
                localBrowse = localPicks[^1];
                localPicks.RemoveAt(localPicks.Count - 1);
                Refresh();
                return;
            }
            // Sin personajes confirmados, vuelve a la preparación del modo local.
            localStep = LocalStep.Setup;
            StartJoinListener();
            Refresh();
            return;
        }

        // Sin paso anterior: singleplayer y entrenamiento vuelven al menú principal; local, a la elección de modo.
        if (IsSingleplayer || IsTraining)
        {
            LeaveLocal();
            BackToMainMenu();
            return;
        }

        LeaveLocal();
        GameSession.SetMode(GameSession.GameMode.Online);
        page = Page.Mode;
        dismissedStatus = null;
        Refresh();
    }

    void StartJoinListener()
    {
        if (joinListener != null) return;
        joinListener = InputSystem.onAnyButtonPress.Call(control => TryJoin(control.device));
    }

    void StopJoinListener()
    {
        joinListener?.Dispose();
        joinListener = null;
    }

    // Una persona por dispositivo: un mando cada una o el teclado (con su ratón).
    void TryJoin(InputDevice device)
    {
        if (localStep != LocalStep.Setup || device == null) return;
        if (device is Mouse) device = Keyboard.current;
        if (device is not Gamepad && device is not Keyboard) return;
        if (joinedDevices.Contains(device) || joinedDevices.Count >= SetupSlots) return;
        joinedDevices.Add(device);
        if (joinedDevices.Count > 1 && AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
    }

    /// <summary>BTN_HostLocal: cambia el número de jugadores (2 → 3 → 4 → 2).</summary>
    public void CyclePlayerCount()
    {
        if (localStep != LocalStep.Setup) return;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        if (IsSingleplayer)
        {
            // Singleplayer: 1 → 2 → 1.
            GameSession.SingleplayerPlayers = GameSession.SingleplayerPlayers >= GameSession.MaxSingleplayerPlayers ? 1 : GameSession.SingleplayerPlayers + 1;
        }
        else if (IsTraining)
        {
            // Entrenamiento: 1 → 2 → 1.
            GameSession.TrainingPlayers = GameSession.TrainingPlayers >= GameSession.MaxTrainingPlayers ? 1 : GameSession.TrainingPlayers + 1;
        }
        else
        {
            int next = GameSession.PlayerCount + 1;
            GameSession.PlayerCount = next > GameSession.MaxPlayersForMode ? GameSession.MinPlayers : next;
        }
        while (joinedDevices.Count > SetupSlots) joinedDevices.RemoveAt(joinedDevices.Count - 1);
        Refresh();
    }

    bool LocalSetupReady => joinedDevices.Count >= SetupSlots;

    /// <summary>BTN_JoinLocal: con todos unidos, pasa a elegir personajes.</summary>
    public void ConfirmLocalSetup()
    {
        if (localStep != LocalStep.Setup || !LocalSetupReady) return;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        StopJoinListener();
        localStep = LocalStep.Characters;
        localPicks.Clear();
        localBrowse = FirstUnlocked(0, 1);
        BeginSimultaneousPick();
        Refresh();
    }

    PlayerCharacterRoster LocalRoster => Lobby != null ? Lobby.Roster : null;

    bool IsLocked(int index)
    {
        PlayerCharacterDefinition character = LocalRoster != null ? LocalRoster.Get(index) : null;
        return character == null || character.locked;
    }

    int FirstUnlocked(int from, int step)
    {
        PlayerCharacterRoster roster = LocalRoster;
        if (roster == null || roster.Count == 0) return 0;
        for (int i = 0; i < roster.Count; i++)
        {
            int index = ((from + step * i) % roster.Count + roster.Count) % roster.Count;
            if (!IsLocked(index)) return index;
        }
        return from;
    }

    void LocalStepCharacter(int step)
    {
        PlayerCharacterRoster roster = LocalRoster;
        if (localStarting || roster == null || roster.Count == 0) return;
        localBrowse = ((localBrowse + step) % roster.Count + roster.Count) % roster.Count;
    }

    void LocalReady()
    {
        if (localStarting) return;
        // Ya han elegido todos: solo se reintenta empezar. Antes cada pulsación añadía otra elección aunque no
        // quedara nadie por elegir (si la red aún no estaba libre se acumulaban: «25/2», «P25») y al empezar se leía
        // el dispositivo de un jugador que no existía (ArgumentOutOfRangeException).
        if (localPicks.Count >= LocalHumans)
        {
            StartLocalMatch();
            return;
        }
        if (IsLocked(localBrowse)) return;
        localPicks.Add(localBrowse);
        if (localPicks.Count < LocalHumans)
        {
            // Turno del siguiente: empieza en un personaje distinto si lo hay (se pueden repetir).
            localBrowse = FirstUnlocked(localBrowse + 1, 1);
            return;
        }
        StartLocalMatch();
    }

    // ============================================================
    // SELECCIÓN SIMULTÁNEA (multijugador local, singleplayer y entrenamiento de 2)
    // ============================================================
    // Cada persona en su lado (J1 a la izquierda, J2 a la derecha), eligiendo a la vez con SU dispositivo: sus
    // flechas, su LISTO. No se puede repetir personaje: el que ya ha confirmado uno lo deja OCUPADO para el otro.
    // El ratón cuenta como del jugador del teclado. Al estar los dos listos, empieza.

    const int SimPlayers = 2;
    const float SimStickThreshold = 0.6f;
    readonly int[] simBrowse = new int[SimPlayers];
    readonly bool[] simReady = new bool[SimPlayers];
    readonly int[] simStick = new int[SimPlayers];
    Button simPrevButton2, simNextButton2, simReadyButton2;
    Vector3 readyButtonHome;
    bool simLayoutApplied;
    int simBackFrame = -1;
    int simStartFrame = -1;

    bool SimultaneousPick =>
        localStep == LocalStep.Characters && LocalHumans == SimPlayers &&
        joinedDevices.Count >= SimPlayers;

    void BeginSimultaneousPick()
    {
        // La pulsación que ha confirmado la preparación no cuenta como LISTO de nadie.
        simStartFrame = Time.frameCount;
        simBrowse[0] = FirstUnlocked(0, 1);
        simBrowse[1] = FirstUnlocked(simBrowse[0] + 1, 1);
        for (int i = 0; i < SimPlayers; i++)
        {
            simReady[i] = false;
            simStick[i] = 0;
        }
    }

    int Other(int player) => 1 - player;

    // Libre para <paramref name="player"/>: desbloqueado y no confirmado ya por el otro.
    bool SimAvailable(int player, int index) =>
        !IsLocked(index) && !(simReady[Other(player)] && simBrowse[Other(player)] == index);

    void SimStep(int player, int step)
    {
        PlayerCharacterRoster roster = LocalRoster;
        if (localStarting || simReady[player] || roster == null || roster.Count == 0) return;
        simBrowse[player] = ((simBrowse[player] + step) % roster.Count + roster.Count) % roster.Count;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        if (joinedDevices[player] is Gamepad stepPad) Racoon.Feedback.Vibration.Haptics.PlayMenu(stepPad, Racoon.Feedback.Vibration.HapticPresets.CharacterStep);
    }

    void SimReady(int player)
    {
        if (localStarting || simReady[player]) return;
        if (!SimAvailable(player, simBrowse[player]))
        {
            // Ocupado o bloqueado: no se confirma (vibra el mando de quien lo intenta).
            if (joinedDevices[player] is Gamepad pad) Racoon.Feedback.Vibration.Haptics.PlayMenu(pad, Racoon.Feedback.Vibration.HapticPresets.Refused);
            return;
        }
        simReady[player] = true;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        if (joinedDevices[player] is Gamepad readyPad) Racoon.Feedback.Vibration.Haptics.PlayMenu(readyPad, Racoon.Feedback.Vibration.HapticPresets.CharacterReady);
        if (simReady[0] && simReady[1])
        {
            localPicks.Clear();
            localPicks.Add(simBrowse[0]);
            localPicks.Add(simBrowse[1]);
            StartLocalMatch();
        }
    }

    // Atrás: si estaba listo, deja de estarlo; si no, vuelve a la preparación.
    void SimBack(int player)
    {
        if (localStarting) return;
        if (simReady[player])
        {
            simReady[player] = false;
            if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
            return;
        }
        LocalBack();
    }

    // Cada dispositivo solo mueve a su jugador.
    void UpdateSimultaneousInput()
    {
        // Ya jugando, el menú está oculto pero localStep sigue en «personajes»: sin esto, el B del dash contaba como
        // «atrás» (quitaba el LISTO y retrocedía pasos, con sonido de botón) y el A / el stick movían la selección.
        if (gameplayStarted || !SimultaneousPick || localStarting || Time.frameCount <= simStartFrame + 1) return;
        for (int player = 0; player < SimPlayers; player++)
        {
            InputDevice device = joinedDevices[player];
            bool left = false, right = false, ready = false, back = false;
            if (device is Gamepad pad && pad.added)
            {
                float x = pad.leftStick.ReadValue().x;
                int stick = x <= -SimStickThreshold ? -1 : x >= SimStickThreshold ? 1 : 0;
                left = pad.dpad.left.wasPressedThisFrame || (stick == -1 && simStick[player] != -1);
                right = pad.dpad.right.wasPressedThisFrame || (stick == 1 && simStick[player] != 1);
                simStick[player] = stick;
                ready = pad.buttonSouth.wasPressedThisFrame || pad.startButton.wasPressedThisFrame;
                back = pad.buttonEast.wasPressedThisFrame;
            }
            else if (device is Keyboard keys && keys.added)
            {
                left = keys.aKey.wasPressedThisFrame || keys.leftArrowKey.wasPressedThisFrame;
                right = keys.dKey.wasPressedThisFrame || keys.rightArrowKey.wasPressedThisFrame;
                ready = keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame ||
                        keys.spaceKey.wasPressedThisFrame;
                back = keys.escapeKey.wasPressedThisFrame || keys.backspaceKey.wasPressedThisFrame;
            }

            if (back)
            {
                // Que HandleBackInput no lo cuente otra vez este mismo frame (volvería dos pasos).
                simBackFrame = Time.frameCount;
                SimBack(player);
                if (!SimultaneousPick) return;
                continue;
            }
            if (left) SimStep(player, -1);
            if (right) SimStep(player, 1);
            if (ready) SimReady(player);
            if (localStarting) return;
        }
    }

    // Botones (ratón): los de la izquierda son de J1 y los creados a la derecha de J2; solo los usa quien juega con
    // el teclado (el ratón va con él). Devuelve el jugador al que pertenecen, o -1 si este ratón no puede tocarlos.
    int MousePlayerFor(int player) =>
        player < joinedDevices.Count && joinedDevices[player] is Keyboard ? player : -1;

    void SimMouseStep(int player, int step)
    {
        if (MousePlayerFor(player) < 0) return;
        SimStep(player, step);
        Refresh();
    }

    void SimMouseReady(int player)
    {
        if (MousePlayerFor(player) < 0) return;
        if (simReady[player]) SimBack(player);
        else SimReady(player);
        Refresh();
    }

    // Monta (o deshace) la disposición de dos columnas: flechas y LISTO también bajo el retrato de la derecha, y el
    // LISTO original bajo el de la izquierda. Se crean copias de los botones del prefab (no hay que tocar la escena).
    void ApplySimultaneousLayout(bool on)
    {
        if (on == simLayoutApplied) return;
        RectTransform leftPortrait = localPreviewImage != null ? localPreviewImage.rectTransform : null;
        RectTransform rightPortrait = rivalPreviewImage != null ? rivalPreviewImage.rectTransform : null;
        if (on && (leftPortrait == null || rightPortrait == null || readyButton == null)) return;
        simLayoutApplied = on;

        if (on)
        {
            Vector3 delta = rightPortrait.position - leftPortrait.position;
            simPrevButton2 ??= CloneButton(previousCharacterButton, "BTN_PreviousCharacter_P2", () => SimMouseStep(1, -1));
            simNextButton2 ??= CloneButton(nextCharacterButton, "BTN_NextCharacter_P2", () => SimMouseStep(1, 1));
            simReadyButton2 ??= CloneButton(readyButton, "BTN_Ready_P2", () => SimMouseReady(1));
            if (simPrevButton2 != null) simPrevButton2.transform.position = previousCharacterButton.transform.position + delta;
            if (simNextButton2 != null) simNextButton2.transform.position = nextCharacterButton.transform.position + delta;

            readyButtonHome = readyButton.transform.position;
            readyButton.transform.position = new Vector3(leftPortrait.position.x, readyButtonHome.y, readyButtonHome.z);
            if (simReadyButton2 != null)
                simReadyButton2.transform.position = new Vector3(rightPortrait.position.x, readyButtonHome.y, readyButtonHome.z);
        }
        else
        {
            readyButton.transform.position = readyButtonHome;
        }

        SetActive(simPrevButton2 != null ? simPrevButton2.gameObject : null, on);
        SetActive(simNextButton2 != null ? simNextButton2.gameObject : null, on);
        SetActive(simReadyButton2 != null ? simReadyButton2.gameObject : null, on);
    }

    static Button CloneButton(Button source, string name, UnityEngine.Events.UnityAction action)
    {
        if (source == null) return null;
        GameObject copy = Instantiate(source.gameObject, source.transform.parent);
        copy.name = name;
        Button button = copy.GetComponent<Button>();
        button.onClick.RemoveAllListeners();
        for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
            button.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
        button.onClick.AddListener(action);
        return button;
    }

    void RefreshSimultaneousUI()
    {
        PlayerCharacterRoster roster = LocalRoster;
        for (int player = 0; player < SimPlayers; player++)
        {
            PlayerCharacterDefinition character = roster != null ? roster.Get(simBrowse[player]) : null;
            bool available = SimAvailable(player, simBrowse[player]);
            bool ready = simReady[player];
            Color shade = available || ready ? Color.white : TakenShade;
            string state = ready ? Loc.F("lobby.slotpicked", player + 1, Loc.T("lobby.readydone"))
                : Loc.F("lobby.slotchoosing", player + 1);
            string name = character != null ? character.DisplayName : Loc.T("lobby.nocharacter");

            bool left = player == 0;
            TMP_Text nameText = left ? characterNameText : rivalNameText;
            TMP_Text stateText = left ? localReadyText : rivalReadyText;
            Image portrait = left ? characterPortraitImage : rivalPortraitImage;
            RawImage previewImage = left ? localPreviewImage : rivalPreviewImage;
            CharacterPreviewStage preview = left ? localPreview : rivalPreview;
            Button prev = left ? previousCharacterButton : simPrevButton2;
            Button next = left ? nextCharacterButton : simNextButton2;
            Button readyBtn = left ? readyButton : simReadyButton2;

            // «J1: Racoon»: a quién es cada lado (el LISTO de debajo dice si ya ha confirmado).
            if (nameText != null) nameText.text = Loc.F("lobby.slotpicked", player + 1, name);
            if (stateText != null) stateText.text = state;
            if (portrait != null)
            {
                Sprite sprite = character != null ? character.portrait : null;
                portrait.sprite = sprite;
                portrait.enabled = sprite != null;
                portrait.color = shade;
            }
            if (previewImage != null) previewImage.color = shade;
            if (preview != null) preview.Show(character);
            if (left && takenLockAnimator != null) takenLockAnimator.SetBool(LockedId, !available && !ready);

            bool canBrowse = !localStarting && !ready;
            if (prev != null) prev.interactable = canBrowse;
            if (next != null) next.interactable = canBrowse;
            if (readyBtn != null)
            {
                readyBtn.interactable = !localStarting && (available || ready);
                TMP_Text label = readyBtn.GetComponentInChildren<TMP_Text>();
                if (label != null)
                    label.text = Loc.T(ready ? "lobby.readydone"
                        : IsLocked(simBrowse[player]) ? "lobby.locked"
                        : !available ? "lobby.taken" : "lobby.ready");
            }
        }

        if (characterRingImage != null && characterColors != null && characterColors.Length > 0)
            characterRingImage.color = characterColors[Mathf.Clamp(simBrowse[0], 0, characterColors.Length - 1)];
        int readyCount = (simReady[0] ? 1 : 0) + (simReady[1] ? 1 : 0);
        if (readyStatusText != null) readyStatusText.text = Loc.F("lobby.playersready", readyCount, SimPlayers);
    }

    void StartLocalMatch()
    {
        if (localStarting) return;

        GameSession.Slots.Clear();
        var used = new System.Collections.Generic.List<int>(localPicks);
        for (int i = 0; i < localPicks.Count; i++)
        {
            GameSession.Slots.Add(new GameSession.LocalSlot
            {
                characterIndex = localPicks[i],
                isAI = false,
                // Singleplayer y entrenamiento con una persona: cualquier dispositivo, como en online.
                // Con dos personas, cada una usa su propio dispositivo.
                device = ((IsSingleplayer || IsTraining) && LocalHumans == 1) || i >= joinedDevices.Count
                    ? null : joinedDevices[i],
            });
        }

        // El resto, IA con personajes al azar (primero los que nadie lleva). Singleplayer y entrenamiento: sin IA.
        int totalPlayers = IsSingleplayer || IsTraining ? GameSession.Slots.Count : GameSession.PlayerCount;
        for (int i = GameSession.Slots.Count; i < totalPlayers; i++)
        {
            int pick = RandomAICharacter(used);
            used.Add(pick);
            GameSession.Slots.Add(new GameSession.LocalSlot { characterIndex = pick, isAI = true });
        }

        localStarting = true;
        StartCoroutine(StartLocalMatchWhenReady());
    }

    int RandomAICharacter(System.Collections.Generic.List<int> used)
    {
        var free = new System.Collections.Generic.List<int>();
        var all = new System.Collections.Generic.List<int>();
        PlayerCharacterRoster roster = LocalRoster;
        for (int i = 0; roster != null && i < roster.Count; i++)
        {
            if (IsLocked(i)) continue;
            all.Add(i);
            if (!used.Contains(i)) free.Add(i);
        }
        var pool = free.Count > 0 ? free : all;
        return pool.Count > 0 ? pool[Random.Range(0, pool.Count)] : 0;
    }

    IEnumerator StartLocalMatchWhenReady()
    {
        // La red puede estar ocupada un momento (iniciando los servicios online al abrir el menú, cerrando la partida
        // anterior...): se espera a que quede libre en vez de ignorar el LISTO.
        float timeout = Time.unscaledTime + 10f;
        while (!CanStartNetwork() && Time.unscaledTime < timeout)
            yield return null;
        if (!CanStartNetwork())
        {
            Debug.LogError("ConnectionMenu: la red sigue ocupada, no se puede empezar la partida local.", this);
            localStarting = false;
            if (SimultaneousPick) simReady[0] = simReady[1] = false;
            yield break;
        }
        networkTestMenu.StartLocalOnlyHost();

        timeout = Time.unscaledTime + 10f;
        while (Time.unscaledTime < timeout)
        {
            NetworkManager manager = NetworkManager.Singleton;
            CharacterLobbyManager lobby = Lobby;
            if (manager != null && manager.IsListening && manager.IsServer && lobby != null && lobby.IsSpawned)
            {
                if (lobby.ServerStartLocalMatch(GameSession.Slots)) yield break;
                break;
            }
            yield return null;
        }

        Debug.LogError("ConnectionMenu: no se pudo empezar la partida local.", this);
        localStarting = false;
        if (SimultaneousPick) simReady[0] = simReady[1] = false;
        if (networkTestMenu != null) networkTestMenu.LeaveGame();
    }

    void RefreshLocal()
    {
        if (localStep == LocalStep.Setup)
        {
            ShowOnly(localPanel);
            RefreshLocalSetupUI();
        }
        else
        {
            ShowOnly(characterSelectionPanel);
            RefreshLocalCharacterUI();
        }
        RefreshStatus(localStep == LocalStep.Characters && !localStarting, false);
    }

    void RefreshLocalSetupUI()
    {
        int count = SetupSlots;

        SetLabel(localTitleText, Loc.T(IsSingleplayer ? "lobby.single.title" : IsTraining ? "lobby.training.title" : "lobby.localmp.title"));
        if (hostLocalButton != null)
            SetLabel(hostLocalButton.GetComponentInChildren<TMP_Text>(), Loc.F("lobby.playercount", count));
        if (joinLocalButton != null)
        {
            joinLocalButton.interactable = LocalSetupReady;
            SetLabel(joinLocalButton.GetComponentInChildren<TMP_Text>(), Loc.T("lobby.start"));
        }
        if (ipInputField != null) SetActive(ipInputField.gameObject, false);

        // Texto de ayuda, quién se ha unido (con qué) y cuántos faltan.
        SetActive(waitingPlayerText, true);
        SetLabel(waitingPlayerText != null ? waitingPlayerText.GetComponent<TMP_Text>() : null,
            IsTraining && count == 1 ? Loc.T("lobby.training.info")
            : IsSingleplayer && count == 1 ? Loc.T("lobby.single.title")
            : Loc.T("lobby.pressjoin"));

        bool showDevices = !((IsTraining || IsSingleplayer) && count == 1);
        SetActive(hostIPAddressText != null ? hostIPAddressText.gameObject : null, showDevices);
        if (showDevices && hostIPAddressText != null)
        {
            var lines = new System.Text.StringBuilder();
            for (int i = 0; i < count; i++)
            {
                string device = i < joinedDevices.Count ? DeviceLabel(joinedDevices[i]) : "...";
                lines.Append(Loc.F("lobby.slot", i + 1, device)).Append('\n');
            }
            hostIPAddressText.text = lines.ToString().TrimEnd();
        }

        SetActive(playerCountText != null ? playerCountText.gameObject : null, showDevices);
        if (showDevices && playerCountText != null)
            playerCountText.text = Loc.F("lobby.players", joinedDevices.Count, count);
    }

    static string DeviceLabel(InputDevice device) =>
        device is Keyboard ? Loc.T("lobby.device.keyboard") : Loc.F("lobby.device.gamepad", device.displayName);

    static void SetLabel(TMP_Text label, string text)
    {
        if (label == null) return;
        // LocalizedText volvería a poner su clave al cambiar de idioma: estos textos los pone el menú cada frame.
        if (label.TryGetComponent(out LocalizedText localized) && localized.enabled) localized.enabled = false;
        if (label.text != text) label.text = text;
    }

    void RefreshLocalCharacterUI()
    {
        if (SimultaneousPick)
        {
            RefreshSimultaneousUI();
            return;
        }

        PlayerCharacterRoster roster = LocalRoster;
        PlayerCharacterDefinition selected = roster != null ? roster.Get(localBrowse) : null;
        bool locked = IsLocked(localBrowse);
        int turn = Mathf.Min(localPicks.Count, LocalHumans - 1);

        if (characterNameText != null) characterNameText.text = selected != null ? selected.DisplayName : Loc.T("lobby.nocharacter");
        if (characterPortraitImage != null)
        {
            Sprite portrait = selected != null ? selected.portrait : null;
            characterPortraitImage.sprite = portrait;
            characterPortraitImage.enabled = portrait != null;
            characterPortraitImage.color = locked ? TakenShade : Color.white;
        }
        if (characterRingImage != null && characterColors != null && characterColors.Length > 0)
            characterRingImage.color = characterColors[Mathf.Clamp(localBrowse, 0, characterColors.Length - 1)];
        if (takenLockAnimator != null) takenLockAnimator.SetBool(LockedId, locked);
        if (localPreviewImage != null) localPreviewImage.color = locked ? TakenShade : Color.white;
        if (localPreview != null) localPreview.Show(selected);

        // Al lado: lo que ha elegido el jugador anterior (en singleplayer, nada: no hay rivales).
        PlayerCharacterDefinition previous = localPicks.Count > 0 && roster != null ? roster.Get(localPicks[^1]) : null;
        if (rivalPreview != null) rivalPreview.Show(previous);
        if (rivalPortraitImage != null)
        {
            rivalPortraitImage.sprite = previous != null ? previous.portrait : null;
            rivalPortraitImage.enabled = previous != null && previous.portrait != null;
        }
        if (rivalNameText != null)
            rivalNameText.text = IsTraining && previous == null ? Loc.T("lobby.training.info")
                : IsSingleplayer ? Loc.T("lobby.single.title")
                : previous != null ? Loc.F("lobby.slotpicked", localPicks.Count, previous.DisplayName) : "";

        if (readyStatusText != null) readyStatusText.text = Loc.F("lobby.playersready", localPicks.Count, LocalHumans);
        if (localReadyText != null) localReadyText.text = Loc.F("lobby.slotchoosing", turn + 1);
        if (rivalReadyText != null)
            rivalReadyText.text = IsTraining && LocalHumans == 1 ? Loc.T("lobby.training.info")
                : "";

        bool canChange = !localStarting;
        if (previousCharacterButton != null) previousCharacterButton.interactable = canChange;
        if (nextCharacterButton != null) nextCharacterButton.interactable = canChange;
        if (readyButton != null)
        {
            readyButton.interactable = canChange && !locked;
            TMP_Text buttonText = readyButton.GetComponentInChildren<TMP_Text>();
            if (buttonText != null) buttonText.text = Loc.T(localStarting ? "lobby.readydone" : locked ? "lobby.locked" : "lobby.ready");
        }
    }

    void OpenPage(Page target)
    {
        page = target;
        dismissedStatus = networkTestMenu != null ? networkTestMenu.Status : null;
        Refresh();
    }

    // ============================================================
    // LOCAL Y ONLINE
    // ============================================================

    // El LocalPanel ya no es LAN: sus dos botones (ya enlazados en el prefab a HostLocal/JoinLocal) son ahora
    // «JUGADORES: N» y «EMPEZAR» de la partida local en una pantalla.
    public void HostLocal() => CyclePlayerCount();

    public void JoinLocal() => ConfirmLocalSetup();

    public void CreateOnline()
    {
        if (!CanStartNetwork()) return;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        networkTestMenu.CreateOnlineGame();
    }

    public void JoinOnline()
    {
        if (!CanStartNetwork()) return;

        string code = joinCodeInputField != null ? joinCodeInputField.text.Trim() : "";
        if (string.IsNullOrEmpty(code))
        {
            Debug.LogWarning("Introduce el código de la partida Online.", this);
            return;
        }

        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        networkTestMenu.SetJoinCode(code.ToUpperInvariant());
        networkTestMenu.JoinOnlineGame();
    }

    /// <summary>Busca partidas online públicas (BTN_SearchOnline).</summary>
    public void SearchOnlineGames()
    {
        if (!CanStartNetwork()) return;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        searchRequested = true;
        networkTestMenu.SearchOnlineGames();
    }

    /// <summary>Entra en la partida de la fila <paramref name="index"/> (BTN_SessionRow_N).</summary>
    public void JoinFoundGame(int index)
    {
        if (!CanStartNetwork()) return;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        networkTestMenu.JoinFoundGame(index);
    }

    public void CopySessionCode()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        if (networkTestMenu != null && !string.IsNullOrEmpty(networkTestMenu.SessionCode))
        {
            GUIUtility.systemCopyBuffer = networkTestMenu.SessionCode;
        }
    }

    public void CancelConnection()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        if (networkTestMenu != null) networkTestMenu.LeaveGame();
        else if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            NetworkManager.Singleton.Shutdown();
    }

    public void ReturnFromLocal()
    {
        if (localStep != LocalStep.None)
        {
            if (!localStarting) LocalBack();
            return;
        }

        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        page = Page.Mode;
        dismissedStatus = null;
        if (networkTestMenu != null) networkTestMenu.LeaveGame();
        else if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            NetworkManager.Singleton.Shutdown();
        Refresh();
    }

    public void ReturnFromOnline()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        page = Page.Mode;
        dismissedStatus = null;
        if (networkTestMenu != null) networkTestMenu.LeaveGame();
        else if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            NetworkManager.Singleton.Shutdown();
        Refresh();
    }

    bool CanStartNetwork()
    {
        if (networkTestMenu == null) return false;
        NetworkManager manager = NetworkManager.Singleton;
        return !networkTestMenu.IsBusy && (manager == null || !manager.IsListening);
    }

    // ============================================================
    // SELECCIÓN DE PERSONAJE
    // ============================================================

    public void PreviousCharacter()
    {
        if (SimultaneousPick) { SimMouseStep(0, -1); return; }   // botones de la izquierda = J1
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        PlayMenuHaptic(Racoon.Feedback.Vibration.HapticPresets.CharacterStep);
        if (localStep == LocalStep.Characters) LocalStepCharacter(-1);
        else if (Lobby != null) Lobby.PreviousCharacter();
        Refresh();
    }

    public void NextCharacter()
    {
        if (SimultaneousPick) { SimMouseStep(0, 1); return; }
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        PlayMenuHaptic(Racoon.Feedback.Vibration.HapticPresets.CharacterStep);
        if (localStep == LocalStep.Characters) LocalStepCharacter(1);
        else if (Lobby != null) Lobby.NextCharacter();
        Refresh();
    }

    public void ReadyCharacter()
    {
        if (SimultaneousPick) { SimMouseReady(0); return; }
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        PlayMenuHaptic(Racoon.Feedback.Vibration.HapticPresets.CharacterReady);
        if (localStep == LocalStep.Characters) LocalReady();
        else if (Lobby != null) Lobby.ReadyLocalPlayer();
        Refresh();
    }

    // Elegir personaje con mando: el cambio y el «listo» se notan en ese mando (con ratón/teclado, nada).
    static void PlayMenuHaptic(Racoon.Feedback.Vibration.HapticCue cue)
    {
        if (InputDeviceTracker.LastUsedDevice is Gamepad pad) Racoon.Feedback.Vibration.Haptics.PlayMenu(pad, cue);
    }

    // ============================================================
    // ESTADO
    // ============================================================

    void Refresh()
    {
        NetworkManager manager = NetworkManager.Singleton;
        CharacterLobbyManager lobby = Lobby;

        bool listening = manager != null && manager.IsListening;
        bool busy = networkTestMenu != null && networkTestMenu.IsBusy;

        if (wasConnected && !listening)
        {
            dismissedStatus = null;
            if (gameplayStarted)
            {
                gameplayStarted = false;
                SetMenuVisible(true);
            }
        }

        wasConnected = listening;
        // Dos columnas (flechas y LISTO por jugador) solo durante la selección simultánea; si no, como en el prefab.
        ApplySimultaneousLayout(SimultaneousPick && !gameplayStarted);
        if (gameplayStarted) return;

        if (listening && lobby != null && lobby.IsSpawned && lobby.GameStarted)
        {
            BeginGameplay();
            return;
        }

        if (localStep != LocalStep.None)
        {
            RefreshLocal();
            return;
        }

        bool selecting = listening && lobby != null && lobby.IsSpawned && lobby.CharacterSelectionActive;
        bool waiting = !selecting && (listening || busy);

        GameObject target;

        if (selecting)
        {
            target = characterSelectionPanel;
            RefreshCharacterUI(lobby);
        }
        else if (waiting && waitingPanel != null)
        {
            target = waitingPanel;
        }
        else
        {
            if (waiting && waitingPanel == null)
            {
                if (shownPanel == onlinePanel) target = onlinePanel;
                else if (shownPanel == localPanel) target = localPanel;
                else target = page == Page.Online ? onlinePanel : localPanel;
            }
            else
            {
                target = page == Page.Local ? localPanel : page == Page.Online ? onlinePanel : modeSelectionPanel;
            }
        }

        ShowOnly(target);

        if (waiting) RefreshWaitingUI(manager);

        SetLocalWaitingUI(waiting && waitingPanel == null);
        RefreshSessionList(target == onlinePanel && !listening, busy);
        RefreshStatus(selecting, waiting);
    }

    // Filas del buscador: «Nombre · 1/2». Sin partida, la fila se oculta; llena o cerrada, no se puede pulsar.
    void RefreshSessionList(bool browsing, bool busy)
    {
        var sessions = networkTestMenu != null ? networkTestMenu.FoundSessions : null;
        if (!browsing) searchRequested = false;

        if (searchSessionsButton != null)
        {
            SetActive(searchSessionsButton.gameObject, browsing);
            searchSessionsButton.interactable = !busy;
            TMP_Text label = searchSessionsButton.GetComponentInChildren<TMP_Text>();
            if (label != null) label.text = Loc.T(sessions == null ? "lobby.search" : "lobby.refresh");
        }

        if (sessionRowButtons != null)
        {
            for (int i = 0; i < sessionRowButtons.Length; i++)
            {
                Button row = sessionRowButtons[i];
                if (row == null) continue;
                bool show = browsing && sessions != null && i < sessions.Count;
                SetActive(row.gameObject, show);
                if (!show) continue;

                var info = sessions[i];
                bool canJoin = NetworkTestMenu.CanJoin(info);
                row.interactable = canJoin && !busy;
                TMP_Text label = row.GetComponentInChildren<TMP_Text>();
                if (label != null)
                {
                    int players = info.MaxPlayers - info.AvailableSlots;
                    string state = canJoin ? "" : " · " + Loc.T(info.AvailableSlots > 0 ? "lobby.closed" : "lobby.full");
                    label.text = $"{info.Name} · {players}/{info.MaxPlayers}{state}";
                }
            }
        }

        // Estado de la búsqueda en el texto de espera del panel (fuera de la búsqueda vuelve a su texto de siempre).
        if (onlineWaitingLabel == null) return;
        if (browsing && searchRequested)
        {
            string message = busy && sessions == null ? Loc.T("lobby.searching")
                : sessions != null && sessions.Count == 0 ? Loc.T("lobby.nogames")
                : busy ? Loc.T("lobby.searching") : "";
            onlineWaitingLabel.text = message;
            SetActive(onlineWaitingPlayerText, !string.IsNullOrEmpty(message));
        }
        else if (onlineWaitingLabel.text != (onlineWaitingDefaultText = Loc.T("lobby.waitingplayer")))
        {
            onlineWaitingLabel.text = onlineWaitingDefaultText;
        }
    }

    void ShowOnly(GameObject target)
    {
        SetActive(modeSelectionPanel, target == modeSelectionPanel);
        SetActive(localPanel, target == localPanel);
        SetActive(onlinePanel, target == onlinePanel);
        SetActive(waitingPanel, target == waitingPanel);
        SetActive(characterSelectionPanel, target == characterSelectionPanel);

        if (target == shownPanel) return;
        shownPanel = target;
        SelectFirstButton(target);
    }

    static void SelectFirstButton(GameObject panel)
    {
        if (panel == null || EventSystem.current == null) return;

        foreach (Selectable selectable in panel.GetComponentsInChildren<Selectable>())
        {
            if (selectable.interactable && selectable is Button)
            {
                EventSystem.current.SetSelectedGameObject(selectable.gameObject);
                return;
            }
        }
    }

    // ============================================================
    // UI DE ESPERA
    // ============================================================

    void RefreshWaitingUI(NetworkManager manager)
    {
        bool connected = manager != null && manager.IsListening && (manager.IsServer || manager.IsConnectedClient);
        bool isHost = manager != null && manager.IsServer;
        string code = networkTestMenu != null ? networkTestMenu.SessionCode : null;
        bool online = page == Page.Online || !string.IsNullOrEmpty(code);

        int maxPlayers = networkTestMenu != null ? networkTestMenu.MaxPlayerCount : 2;
        int players = Lobby != null && Lobby.IsSpawned ? Lobby.ConnectedCount : networkTestMenu != null ? networkTestMenu.ConnectedPlayerCount : 0;

        if (waitingTitleText != null)
        {
            waitingTitleText.text = Loc.T(!connected ? "lobby.connecting" : isHost ? "lobby.waitingrival" : "lobby.waitinghost");
        }

        if (sessionCodeText != null) sessionCodeText.text = online ? code : "";

        SetActive(sessionCodeText != null ? sessionCodeText.gameObject : null, online && !string.IsNullOrEmpty(code));
        SetActive(copyCodeButton, online && isHost && !string.IsNullOrEmpty(code));

        if (hostIPAddressText != null)
        {
            hostIPAddressText.text = isHost && !online ? Loc.F("lobby.yourip", networkTestMenu?.LocalIPAddress) : "";
            hostIPAddressText.gameObject.SetActive(isHost && !online);
        }

        if (playerCountText != null && !online)
        {
            playerCountText.text = Loc.F("lobby.players", connected ? Mathf.Max(players, 1) : 0, maxPlayers);
        }

        if (online)
        {
            if (onlineWaitingPlayerText != null) onlineWaitingPlayerText.SetActive(true);

            if (onlineSessionCodeText != null)
            {
                if (networkTestMenu != null && networkTestMenu.IsBusy && string.IsNullOrEmpty(code))
                    onlineSessionCodeText.text = Loc.T("lobby.creating");
                else if (!string.IsNullOrEmpty(code))
                    onlineSessionCodeText.text = Loc.F("lobby.code", code);
                else
                    onlineSessionCodeText.text = Loc.T("lobby.connecting");
            }

            if (onlinePlayerCountText != null)
            {
                onlinePlayerCountText.text = Loc.F("lobby.players", connected ? Mathf.Max(players, 1) : 0, maxPlayers);
            }
        }
    }

    void SetLocalWaitingUI(bool active)
    {
        if (waitingPanel != null) return;

        bool localWaiting = active && page == Page.Local;
        bool onlineWaiting = active && page == Page.Online;

        SetActive(waitingPlayerText, localWaiting);
        SetActive(hostIPAddressText != null ? hostIPAddressText.gameObject : null, localWaiting);
        SetActive(playerCountText != null ? playerCountText.gameObject : null, localWaiting);

        SetActive(onlineWaitingPlayerText, onlineWaiting);
        SetActive(onlineSessionCodeText != null ? onlineSessionCodeText.gameObject : null, onlineWaiting);
        SetActive(onlinePlayerCountText != null ? onlinePlayerCountText.gameObject : null, onlineWaiting);
    }

    void RefreshStatus(bool selecting, bool waiting)
    {
        if (statusText == null) return;

        string status = networkTestMenu != null ? networkTestMenu.Status : null;
        string message = selecting ? "" : waiting || status != dismissedStatus ? status : "";

        statusText.text = message ?? "";
        statusText.gameObject.SetActive(!string.IsNullOrEmpty(message));
    }

    void RefreshCharacterUI(CharacterLobbyManager lobby)
    {
        if (characterNameText != null) characterNameText.text = lobby.SelectedCharacterName;

        if (characterPortraitImage != null)
        {
            Sprite portrait = lobby.SelectedCharacterPortrait;
            characterPortraitImage.sprite = portrait;
            characterPortraitImage.enabled = portrait != null;
        }

        if (characterRingImage != null && characterColors != null && characterColors.Length > 0)
        {
            characterRingImage.color = characterColors[Mathf.Clamp(lobby.LocalSelectedCharacter, 0, characterColors.Length - 1)];
        }

        // Ya lo ha confirmado el rival: sombra sobre el retrato y el visor, candado, y no se puede confirmar.
        bool taken = lobby.IsSelectedCharacterTaken;
        if (takenLockAnimator != null) takenLockAnimator.SetBool(LockedId, taken);
        if (characterPortraitImage != null) characterPortraitImage.color = taken ? TakenShade : Color.white;
        if (localPreviewImage != null) localPreviewImage.color = taken ? TakenShade : Color.white;

        // Visor 3D propio y del rival (lo que tiene marcado ahora mismo).
        if (localPreview != null) localPreview.Show(lobby.SelectedCharacter);
        var rival = lobby.RivalCharacter;
        if (rivalPreview != null) rivalPreview.Show(rival);
        if (rivalPortraitImage != null)
        {
            Sprite rivalSprite = rival != null ? rival.portrait : null;
            rivalPortraitImage.sprite = rivalSprite;
            rivalPortraitImage.enabled = rivalSprite != null;
        }
        if (rivalNameText != null)
        {
            rivalNameText.text = rival == null ? Loc.T("lobby.rivalwaiting")
                : Loc.F(lobby.IsRivalReady ? "lobby.rivalready" : "lobby.rival", rival.DisplayName);
        }

        if (readyStatusText != null) readyStatusText.text = Loc.F("lobby.playersready", lobby.ReadyCount, lobby.MaxPlayers);
        if (localReadyText != null) localReadyText.text = Loc.T(lobby.IsLocalReady ? "lobby.you.ready" : "lobby.you.choosing");
        if (rivalReadyText != null) rivalReadyText.text = Loc.T(lobby.IsRivalReady ? "lobby.rival.ready" : "lobby.rival.choosing");

        bool canChange = !lobby.IsLocalReady;

        if (previousCharacterButton != null) previousCharacterButton.interactable = canChange;
        if (nextCharacterButton != null) nextCharacterButton.interactable = canChange;

        if (readyButton != null)
        {
            readyButton.interactable = canChange && !taken;
            TMP_Text buttonText = readyButton.GetComponentInChildren<TMP_Text>();
            if (buttonText != null) buttonText.text = Loc.T(lobby.IsLocalReady ? "lobby.readydone" : lobby.IsSelectedCharacterLocked ? "lobby.locked" : taken ? "lobby.taken" : "lobby.ready");
        }
    }

    // ============================================================
    // COMIENZO DE PARTIDA
    // ============================================================

    void BeginGameplay()
    {
        gameplayStarted = true;
        shownPanel = null;
        StopJoinListener();
        localStarting = false;

        StartCoroutine(BeginGameplayTransition());
    }

    IEnumerator BeginGameplayTransition()
    {
        PlayerController.SetLocalInputEnabled(false);

        if (SceneTransitionManager.Instance != null)
        {
            yield return SceneTransitionManager.Instance.FadeToBlack();
        }

        if (PersistentMusic.Instance != null)
        {
            PersistentMusic.Instance.StopMusic();
        }

        SetMenuVisible(false);
        // Que no quede seleccionado ningún botón del menú oculto (el Submit del mando lo pulsaría).
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);

        if (gameplayUI != null)
            gameplayUI.SetActive(true);

        while (PlayerController.Local == null)
        {
            yield return null;
        }

        PlayerController.SetLocalInputEnabled(false);
        yield return null;

        if (SceneTransitionManager.Instance != null)
        {
            yield return SceneTransitionManager.Instance.FadeFromBlack();
        }

        MatchTimer matchTimer = FindFirstObjectByType<MatchTimer>();

        if (countdownUI != null)
        {
            yield return countdownUI.PlayCountdown(
                () =>
                {
                    if (AudioManager.Instance != null)
                    {
                        AudioManager.Instance.PlayMusic(0);
                    }

                    StartActualMatch(matchTimer);
                }
            );
        }
        else
        {
            Debug.LogWarning("ConnectionMenu: no hay MatchCountdownUI asignado.");

            if (AudioManager.Instance != null)
            {
                AudioManager.Instance.PlayMusic(0);
            }

            StartActualMatch(matchTimer);
        }
    }

    void StartActualMatch(MatchTimer matchTimer)
    {
        if (IsTraining)
        {
            // Entrenamiento libre: el reloj no arranca, así que la partida no se acaba. Se sale desde la pausa.
        }
        else if (matchTimer != null)
        {
            matchTimer.ServerStartMatch();
        }
        else
        {
            Debug.LogWarning("ConnectionMenu: no se encontró MatchTimer.");
        }

        PlayerController.SetLocalInputEnabled(true);

        Racoon.GameLog.Log("START!! La partida ha comenzado.");
    }

    void SetMenuVisible(bool visible)
    {
        if (connectionMenu != null)
        {
            if (connectionMenu == gameObject)
            {
                foreach (Canvas canvas in GetComponentsInChildren<Canvas>(true))
                {
                    canvas.enabled = visible;
                }
            }
            else
            {
                connectionMenu.SetActive(visible);
            }
        }

        Cursor.visible = visible;
        // Confined y no Locked: con el cursor bloqueado la posición del ratón se queda en el centro de la pantalla y el
        // apuntado con ratón (PlayerInputHandler.PointerPosition) dejaba de funcionar.
        Cursor.lockState = visible ? CursorLockMode.None : CursorLockMode.Confined;
    }

    public void CloseConnectionMenu()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        gameplayStarted = true;
        SetMenuVisible(false);
    }

    public async void BackToMainMenu()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(SfxId.ButtonUI);
        Time.timeScale = 1f;
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;

        NetworkManager oldNetworkManager = NetworkManager.Singleton;

        if (networkTestMenu != null)
        {
            networkTestMenu.LeaveGame();

            while (networkTestMenu != null && networkTestMenu.IsBusy)
            {
                await System.Threading.Tasks.Task.Yield();
            }
        }
        else if (oldNetworkManager != null && oldNetworkManager.IsListening)
        {
            oldNetworkManager.Shutdown();
        }

        if (oldNetworkManager != null)
        {
            while (oldNetworkManager.IsListening || oldNetworkManager.ShutdownInProgress)
            {
                await System.Threading.Tasks.Task.Yield();
            }
        }

        if (oldNetworkManager != null)
        {
            Destroy(oldNetworkManager.gameObject);
            await System.Threading.Tasks.Task.Yield();
        }

        GameSession.Reset();
        SceneManager.LoadScene(mainMenuSceneName);
    }

    static void SetActive(GameObject target, bool active)
    {
        if (target != null && target.activeSelf != active)
        {
            target.SetActive(active);
        }
    }
}