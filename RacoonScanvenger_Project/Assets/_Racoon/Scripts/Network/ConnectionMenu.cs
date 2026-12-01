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

    bool IsSingleplayer => GameSession.Mode == GameSession.GameMode.Singleplayer;
    // Entrenamiento: como el multijugador local (cada persona se une con su dispositivo) pero de 1 a 2, sin IA ni reloj.
    static bool IsTraining => GameSession.IsTraining;
    int LocalHumans => IsSingleplayer ? 1 : IsTraining ? GameSession.TrainingPlayers : GameSession.PlayerCount;
    // Plazas de la preparación (dispositivos que se pueden unir).
    int SetupSlots => IsTraining ? GameSession.TrainingPlayers : GameSession.PlayerCount;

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
        Refresh();
        HandleInputMode();
        HandleBackInput();
    }

    void LateUpdate()
    {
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

        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        OpenPage(Page.Mode);
    }

    /// <summary>BTN_Local: multijugador local en una pantalla (sustituye a la antigua partida por LAN).</summary>
    public void OpenLocal()
    {
        // Bloqueado hasta nuevo aviso: el botón no hace nada.
        if (GameSession.LocalModesLocked) return;

        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        GameSession.SetMode(GameSession.GameMode.LocalShared);
        EnterLocalSetup();
        OpenPage(Page.Local);
    }

    public void OpenOnline()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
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

        if (!IsSingleplayer)
        {
            // Revancha: los mismos mandos de la partida anterior; si no, quien ha navegado el menú es P1.
            foreach (GameSession.LocalSlot slot in GameSession.Slots)
                if (!slot.isAI && slot.device != null && slot.device.added) TryJoin(slot.device);
            if (joinedDevices.Count == 0) TryJoin(InputDeviceTracker.LastUsedDevice ?? (InputDevice)Keyboard.current);
            StartJoinListener();
        }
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
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);

        if (localStep == LocalStep.Characters)
        {
            // Deshace el último personaje elegido; con ninguno, vuelve a la preparación.
            if (localPicks.Count > 0)
            {
                localBrowse = localPicks[^1];
                localPicks.RemoveAt(localPicks.Count - 1);
            }
            else
            {
                localStep = LocalStep.Setup;
                if (!IsSingleplayer) StartJoinListener();
            }
            Refresh();
            return;
        }

        // Desde la preparación: singleplayer y entrenamiento vuelven al menú principal; local, a la elección de modo.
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
        if (localStep != LocalStep.Setup || IsSingleplayer || device == null) return;
        if (device is Mouse) device = Keyboard.current;
        if (device is not Gamepad && device is not Keyboard) return;
        if (joinedDevices.Contains(device) || joinedDevices.Count >= SetupSlots) return;
        joinedDevices.Add(device);
        if (joinedDevices.Count > 1 && AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
    }

    /// <summary>BTN_HostLocal: cambia el número de jugadores (2 → 3 → 4 → 2).</summary>
    public void CyclePlayerCount()
    {
        if (localStep != LocalStep.Setup) return;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        if (IsTraining)
        {
            // Entrenamiento: 1 → 2 → 1.
            GameSession.TrainingPlayers = GameSession.TrainingPlayers >= GameSession.MaxTrainingPlayers ? 1 : GameSession.TrainingPlayers + 1;
        }
        else
        {
            int next = GameSession.PlayerCount + 1;
            GameSession.PlayerCount = next > GameSession.MaxLocalPlayers ? GameSession.MinPlayers : next;
        }
        while (joinedDevices.Count > SetupSlots) joinedDevices.RemoveAt(joinedDevices.Count - 1);
        Refresh();
    }

    bool LocalSetupReady => IsSingleplayer || joinedDevices.Count >= SetupSlots;

    /// <summary>BTN_JoinLocal: con todos unidos, pasa a elegir personajes.</summary>
    public void ConfirmLocalSetup()
    {
        if (localStep != LocalStep.Setup || !LocalSetupReady) return;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        StopJoinListener();
        localStep = LocalStep.Characters;
        localPicks.Clear();
        localBrowse = FirstUnlocked(0, 1);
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
        if (localStarting || IsLocked(localBrowse)) return;
        localPicks.Add(localBrowse);
        if (localPicks.Count < LocalHumans)
        {
            // Turno del siguiente: empieza en un personaje distinto si lo hay (se pueden repetir).
            localBrowse = FirstUnlocked(localBrowse + 1, 1);
            return;
        }
        StartLocalMatch();
    }

    void StartLocalMatch()
    {
        if (!CanStartNetwork()) return;

        GameSession.Slots.Clear();
        var used = new System.Collections.Generic.List<int>(localPicks);
        for (int i = 0; i < localPicks.Count; i++)
        {
            GameSession.Slots.Add(new GameSession.LocalSlot
            {
                characterIndex = localPicks[i],
                isAI = false,
                // Singleplayer: cambia al último dispositivo usado, como en online. Local: el suyo y ningún otro.
                // Entrenamiento con una persona: como singleplayer (cualquier dispositivo).
                device = IsSingleplayer || (IsTraining && LocalHumans == 1) ? null : joinedDevices[i],
            });
        }

        // El resto, IA con personajes al azar (primero los que nadie lleva).
        int totalPlayers = IsTraining ? GameSession.Slots.Count : GameSession.PlayerCount;
        for (int i = GameSession.Slots.Count; i < totalPlayers; i++)
        {
            int pick = RandomAICharacter(used);
            used.Add(pick);
            GameSession.Slots.Add(new GameSession.LocalSlot { characterIndex = pick, isAI = true });
        }

        localStarting = true;
        networkTestMenu.StartLocalOnlyHost();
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
        float timeout = Time.unscaledTime + 10f;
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

        SetLabel(localTitleText, Loc.T(IsTraining ? "lobby.training.title" : IsSingleplayer ? "lobby.single.title" : "lobby.localmp.title"));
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
            IsSingleplayer ? Loc.F("lobby.single.info", count - 1)
            : IsTraining && count == 1 ? Loc.T("lobby.training.info")
            : Loc.T("lobby.pressjoin"));

        bool showDevices = !IsSingleplayer && !(IsTraining && count == 1);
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
        PlayerCharacterRoster roster = LocalRoster;
        PlayerCharacterDefinition selected = roster != null ? roster.Get(localBrowse) : null;
        bool locked = IsLocked(localBrowse);
        int turn = Mathf.Min(localPicks.Count, LocalHumans - 1);

        if (characterNameText != null) characterNameText.text = selected != null ? selected.displayName : Loc.T("lobby.nocharacter");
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

        // Al lado: lo que ha elegido el jugador anterior (en singleplayer, nada: los rivales son la IA).
        PlayerCharacterDefinition previous = localPicks.Count > 0 && roster != null ? roster.Get(localPicks[^1]) : null;
        if (rivalPreview != null) rivalPreview.Show(previous);
        if (rivalPortraitImage != null)
        {
            rivalPortraitImage.sprite = previous != null ? previous.portrait : null;
            rivalPortraitImage.enabled = previous != null && previous.portrait != null;
        }
        if (rivalNameText != null)
            rivalNameText.text = IsTraining && previous == null ? Loc.T("lobby.training.info")
                : IsSingleplayer ? Loc.F("lobby.vsai", GameSession.PlayerCount - 1)
                : previous != null ? Loc.F("lobby.slotpicked", localPicks.Count, previous.displayName) : "";

        if (readyStatusText != null) readyStatusText.text = Loc.F("lobby.playersready", localPicks.Count, LocalHumans);
        if (localReadyText != null) localReadyText.text = Loc.F("lobby.slotchoosing", turn + 1);
        if (rivalReadyText != null)
            rivalReadyText.text = IsTraining && LocalHumans == 1 ? Loc.T("lobby.training.info")
                : IsSingleplayer ? Loc.F("lobby.vsai", GameSession.PlayerCount - 1) : "";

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
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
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

        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        networkTestMenu.SetJoinCode(code.ToUpperInvariant());
        networkTestMenu.JoinOnlineGame();
    }

    /// <summary>Busca partidas online públicas (BTN_SearchOnline).</summary>
    public void SearchOnlineGames()
    {
        if (!CanStartNetwork()) return;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        searchRequested = true;
        networkTestMenu.SearchOnlineGames();
    }

    /// <summary>Entra en la partida de la fila <paramref name="index"/> (BTN_SessionRow_N).</summary>
    public void JoinFoundGame(int index)
    {
        if (!CanStartNetwork()) return;
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        networkTestMenu.JoinFoundGame(index);
    }

    public void CopySessionCode()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        if (networkTestMenu != null && !string.IsNullOrEmpty(networkTestMenu.SessionCode))
        {
            GUIUtility.systemCopyBuffer = networkTestMenu.SessionCode;
        }
    }

    public void CancelConnection()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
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

        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        page = Page.Mode;
        dismissedStatus = null;
        if (networkTestMenu != null) networkTestMenu.LeaveGame();
        else if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            NetworkManager.Singleton.Shutdown();
        Refresh();
    }

    public void ReturnFromOnline()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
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
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        if (localStep == LocalStep.Characters) LocalStepCharacter(-1);
        else if (Lobby != null) Lobby.PreviousCharacter();
        Refresh();
    }

    public void NextCharacter()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        if (localStep == LocalStep.Characters) LocalStepCharacter(1);
        else if (Lobby != null) Lobby.NextCharacter();
        Refresh();
    }

    public void ReadyCharacter()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        if (localStep == LocalStep.Characters) LocalReady();
        else if (Lobby != null) Lobby.ReadyLocalPlayer();
        Refresh();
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
                : Loc.F(lobby.IsRivalReady ? "lobby.rivalready" : "lobby.rival", rival.displayName);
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

        Debug.Log("START!! La partida ha comenzado.");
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
        Cursor.lockState = visible ? CursorLockMode.None : CursorLockMode.Locked;
    }

    public void CloseConnectionMenu()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
        gameplayStarted = true;
        SetMenuVisible(false);
    }

    public async void BackToMainMenu()
    {
        if (AudioManager.Instance != null) AudioManager.Instance.PlaySFX(23);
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