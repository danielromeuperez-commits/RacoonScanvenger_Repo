using Unity.Netcode;
using UnityEngine;

namespace Racoon
{
    /// <summary>
    /// Reloj de la partida compartido por todas las máquinas: el del servidor (NetworkManager.ServerTime) menos el
    /// tiempo que la partida ha estado en pausa. El reloj de Netcode no se para con Time.timeScale = 0, así que todo
    /// lo que guarda «hasta cuándo dura» en hora de servidor (fin de la partida, chile, mecha de las palomitas,
    /// invisibilidad, reaparición de las cajas...) usa este reloj para quedarse congelado durante la pausa.
    /// La pausa solo existe en las partidas locales (un solo equipo); en online nunca se pausa y es igual que ServerTime.
    /// </summary>
    public static class GameClock
    {
        static double pausedTotal;
        static double pauseStartedAt = -1d;

        public static bool Paused => pauseStartedAt >= 0d;

        static double Raw
        {
            get
            {
                NetworkManager network = NetworkManager.Singleton;
                return network != null && network.IsListening ? network.ServerTime.Time : Time.unscaledTimeAsDouble;
            }
        }

        /// <summary>Hora de partida (segundos). Se para mientras la partida está en pausa.</summary>
        public static double Now => (Paused ? pauseStartedAt : Raw) - pausedTotal;

        /// <summary>Para o reanuda el reloj (solo partidas locales: lo llama el menú de pausa).</summary>
        public static void SetPaused(bool paused)
        {
            if (paused == Paused) return;
            if (paused) pauseStartedAt = Raw;
            else
            {
                pausedTotal += System.Math.Max(0d, Raw - pauseStartedAt);
                pauseStartedAt = -1d;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            pausedTotal = 0d;
            pauseStartedAt = -1d;
        }
    }
}
