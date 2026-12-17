using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Racoon.Network
{
    /// <summary>
    /// Modo de la partida elegido en los menús. Es estático para que sobreviva al cambio de escena
    /// (SCN_MainMenu → escena de juego).
    ///  - Online: como siempre (Relay), 2 jugadores, cada uno en su equipo.
    ///  - LocalShared: multijugador local en UNA pantalla (cámara compartida), de 2 a 4 personas, un dispositivo cada una.
    ///  - Singleplayer: partida normal (con reloj) con 1 o 2 personas, sin IA.
    ///  - Training: escena de entrenamiento con 1 o 2 personas en la misma pantalla, sin IA ni tiempo límite.
    /// En los modos locales el equipo hace de host sin aceptar conexiones de fuera y crea a todos los jugadores él mismo.
    /// </summary>
    public static class GameSession
    {
        public enum GameMode
        {
            Online = 0,
            LocalShared = 1,
            Singleplayer = 2,
            Training = 3,
        }

        public const int MinPlayers = 2;
        public const int MaxLocalPlayers = 4;
        /// <summary>
        /// Tope TEMPORAL del multijugador local en una pantalla, hasta que el HUD esté preparado para 3-4 personas.
        /// Subirlo a <see cref="MaxLocalPlayers"/> para volver a abrirlo.
        /// </summary>
        public const int MaxLocalSharedPlayers = 2;

        /// <summary>Máximo de jugadores en total del modo actual (el multijugador local tiene su propio tope).</summary>
        public static int MaxPlayersForMode => Mode == GameMode.LocalShared ? MaxLocalSharedPlayers
            : Mode == GameMode.Singleplayer ? MaxSingleplayerPlayers : MaxLocalPlayers;

        /// <summary>Un jugador de una partida local: personaje, si es IA y (si es persona) su dispositivo.</summary>
        public sealed class LocalSlot
        {
            public int characterIndex;
            public bool isAI;
            public InputDevice device;
        }

        public static GameMode Mode { get; private set; } = GameMode.Online;

        static int playerCount = MinPlayers;

        /// <summary>Personas en el multijugador local. 2-4 (singleplayer y entrenamiento tienen su propio contador).</summary>
        public static int PlayerCount
        {
            get => playerCount;
            set => playerCount = Mathf.Clamp(value, MinPlayers, MaxPlayersForMode);
        }

        /// <summary>Partida sin red real (todos los jugadores los crea este equipo).</summary>
        public static bool IsLocalMatch => Mode != GameMode.Online;

        /// <summary>Singleplayer: 1 o 2 personas, sin IA y con reloj de partida.</summary>
        public static bool IsSingleplayer => Mode == GameMode.Singleplayer;

        public const int MaxSingleplayerPlayers = 2;
        static int singleplayerPlayers = 1;

        /// <summary>Personas en singleplayer (1-2), cada una con su dispositivo si son 2.</summary>
        public static int SingleplayerPlayers
        {
            get => singleplayerPlayers;
            set => singleplayerPlayers = Mathf.Clamp(value, 1, MaxSingleplayerPlayers);
        }

        /// <summary>Entrenamiento: 1 o 2 personas, sin IA y sin reloj de partida.</summary>
        public static bool IsTraining => Mode == GameMode.Training;

        public const int MaxTrainingPlayers = 2;
        static int trainingPlayers = 1;

        /// <summary>Personas en el entrenamiento (1-2), cada una con su dispositivo si son 2.</summary>
        public static int TrainingPlayers
        {
            get => trainingPlayers;
            set => trainingPlayers = Mathf.Clamp(value, 1, MaxTrainingPlayers);
        }

        /// <summary>
        /// Varias personas miran la misma pantalla: los efectos de cámara de un solo jugador no se ven (solo los que
        /// afectan a todos: tiempo, eventos, final de partida...).
        /// </summary>
        public static bool SharedScreen => Mode == GameMode.LocalShared || (Mode == GameMode.Training && trainingPlayers > 1)
            || (Mode == GameMode.Singleplayer && singleplayerPlayers > 1);

        /// <summary>Los jugadores de la partida local en orden (P1, P2...). Vacía en online.</summary>
        public static readonly List<LocalSlot> Slots = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Mode = GameMode.Online;
            playerCount = MinPlayers;
            trainingPlayers = 1;
            singleplayerPlayers = 1;
            Slots.Clear();
        }

        public static void SetMode(GameMode mode)
        {
            Mode = mode;
            Slots.Clear();
            // Al pasar a un modo con menos plazas, se ajusta.
            playerCount = Mathf.Clamp(playerCount, MinPlayers, MaxPlayersForMode);
        }

        /// <summary>Vuelve al modo por defecto (online). Al salir al menú principal.</summary>
        public static void Reset() => SetMode(GameMode.Online);
    }
}
