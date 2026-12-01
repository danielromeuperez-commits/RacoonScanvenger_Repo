using System.Collections.Generic;
using UnityEngine;

namespace Racoon.Gameplay
{
    /// <summary>
    /// Puntos de aparición de la escena. El servidor reserva uno libre para cada jugador que entra
    /// y lo libera cuando se va, así nunca aparecen dos jugadores en el mismo punto.
    /// </summary>
    public class PlayerSpawnPoints : MonoBehaviour
    {
        public enum SelectionMode
        {
            InOrder, // Host -> primer punto, siguiente jugador -> segundo...
            Random,
        }

        [SerializeField] Transform[] points;
        [SerializeField] SelectionMode selection = SelectionMode.InOrder;
        [Tooltip("Partidas de 3-4 jugadores con menos puntos: distancia lateral de los puntos extra (m).")]
        [SerializeField, Min(0.5f)] float extraSpacing = 1.5f;

        static PlayerSpawnPoints instance;
        readonly Dictionary<ulong, int> reservedByClient = new();

        void Awake() => instance = this;

        void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        /// <summary>
        /// Solo servidor. Devuelve el punto reservado para ese cliente, o null si están todos ocupados.
        /// Si no hay PlayerSpawnPoints en la escena, usa el origen y avisa.
        /// </summary>
        public static Pose? Reserve(ulong clientId)
        {
            if (instance == null || instance.points == null || instance.points.Length == 0)
            {
                Debug.LogWarning("No hay PlayerSpawnPoints con puntos en la escena: el jugador aparece en el origen.");
                return new Pose(Vector3.zero, Quaternion.identity);
            }
            return instance.ReserveInternal(clientId);
        }

        /// <summary>Solo servidor. Libera el punto del cliente que se ha ido.</summary>
        public static void Release(ulong clientId)
        {
            if (instance != null) instance.reservedByClient.Remove(clientId);
        }

        public static void ReleaseAll()
        {
            if (instance != null) instance.reservedByClient.Clear();
        }

        Pose? ReserveInternal(ulong clientId)
        {
            if (!reservedByClient.TryGetValue(clientId, out int index))
            {
                var free = new List<int>();
                for (int i = 0; i < points.Length; i++)
                    if (points[i] != null && !reservedByClient.ContainsValue(i)) free.Add(i);

                if (free.Count == 0)
                {
                    // Más jugadores que puntos (partidas locales de 3-4): puntos extra junto a los de la escena.
                    index = NextExtraIndex();
                    reservedByClient[clientId] = index;
                    return ExtraPose(index);
                }
                index = selection == SelectionMode.Random ? free[Random.Range(0, free.Count)] : free[0];
                reservedByClient[clientId] = index;
            }

            if (index >= points.Length) return ExtraPose(index);
            Transform point = points[index];
            return new Pose(point.position, point.rotation);
        }

        int NextExtraIndex()
        {
            int index = points.Length;
            while (reservedByClient.ContainsValue(index)) index++;
            return index;
        }

        // El punto extra n se pone a un lado de un punto de la escena (alternando), en el suelo de la NavMesh si la hay.
        Pose ExtraPose(int index)
        {
            var valid = new List<Transform>();
            foreach (Transform t in points) if (t != null) valid.Add(t);
            if (valid.Count == 0) return new Pose(Vector3.zero, Quaternion.identity);

            int extra = index - points.Length;
            Transform basePoint = valid[extra % valid.Count];
            float side = (extra / valid.Count) % 2 == 0 ? 1f : -1f;
            float distance = extraSpacing * (1 + extra / (valid.Count * 2));
            Vector3 position = basePoint.position + basePoint.right * (side * distance);
            if (UnityEngine.AI.NavMesh.SamplePosition(position, out UnityEngine.AI.NavMeshHit hit, extraSpacing, UnityEngine.AI.NavMesh.AllAreas))
                position = hit.position;
            return new Pose(position, basePoint.rotation);
        }

        void OnDrawGizmos()
        {
            if (points == null) return;
            Gizmos.color = Color.green;
            foreach (Transform point in points)
            {
                if (point == null) continue;
                Gizmos.DrawWireSphere(point.position, 0.5f);
                Gizmos.DrawRay(point.position, point.forward);
            }
        }
    }
}
