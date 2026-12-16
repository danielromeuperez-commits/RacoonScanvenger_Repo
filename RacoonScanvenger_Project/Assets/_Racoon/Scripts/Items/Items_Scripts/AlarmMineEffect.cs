using System;
using Racoon.Player;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Despertador-mina (Item Box). Al usarlo se planta en el suelo justo donde está el jugador; tras
    /// <see cref="armDelay"/> segundos se activa y al primero que pase por encima (también quien lo puso) se le pega:
    /// anda más lento, no puede correr, el mando le vibra a tope, la pantalla le tiembla (si no es pantalla compartida)
    /// y su modelo tiembla para todos (AlarmMine → PlayerController.ServerStickAlarm → PlayerAlarmStuck).
    /// No se apunta: un toque y queda plantado.
    /// </summary>
    [Serializable]
    public class AlarmMineEffect : ItemEffect
    {
        [Tooltip("PF_AlarmMine (NetworkObject + AlarmMine + trigger).")]
        [SerializeField] NetworkObject minePrefab;

        [Tooltip("Segundos desde que se planta hasta que se activa (da tiempo a irse).")]
        [SerializeField, Min(0.2f)] float armDelay = 1.5f;

        [Tooltip("Segundos que se queda pegado a quien lo pisa.")]
        [SerializeField, Min(0.5f)] float stuckDuration = 6f;

        [Tooltip("Velocidad al andar con el despertador pegado (1 = normal). Además no puede correr.")]
        [SerializeField, Range(0.1f, 1f)] float stuckSpeedMultiplier = 0.5f;

        [Tooltip("Segundos que aguanta plantado sin que nadie lo pise antes de apagarse.")]
        [SerializeField, Min(5f)] float lifetime = 60f;

        [Tooltip("Capas del suelo donde se apoya.")]
        [SerializeField] LayerMask groundMask = 1 << 0 | 1 << 3;

        public override void ServerUse(PlayerController user, ItemData item)
        {
            if (user == null || !NetworkManager.Singleton.IsServer || minePrefab == null) return;

            // A los pies: el suelo justo debajo (por si está en una rampa o en un escalón).
            Vector3 feet = user.transform.position;
            if (Physics.Raycast(feet + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 2f, groundMask,
                    QueryTriggerInteraction.Ignore))
                feet = hit.point;
            Vector3 forward = Vector3.ProjectOnPlane(user.transform.forward, Vector3.up);
            Quaternion rotation = forward.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(forward) : Quaternion.identity;

            NetworkObject mine = UnityEngine.Object.Instantiate(minePrefab, feet, rotation);
            if (mine.TryGetComponent(out AlarmMine alarm))
                alarm.ServerSetup(user, armDelay, stuckDuration, stuckSpeedMultiplier, lifetime);
            mine.Spawn();
        }
    }
}
