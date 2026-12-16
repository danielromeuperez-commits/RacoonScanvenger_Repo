using System;
using Racoon.Player;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>UI de un objeto equipado (ver <see cref="ItemEffect.OwnerHudPrefab"/>).</summary>
    public interface IItemHud
    {
        void Bind(PlayerController player);
    }

    /// <summary>
    /// Lo que hace un objeto al usarse. Para crear un objeto nuevo:
    /// 1. Crea una clase que herede de ItemEffect y márcala con [Serializable].
    /// 2. Añade sus parámetros como campos serializados y sobrescribe ServerUse.
    /// Aparecerá automáticamente en el desplegable "Effect" de cualquier ItemData.
    /// </summary>
    [Serializable]
    public abstract class ItemEffect
    {
        /// <summary>
        /// Se ejecuta SOLO en el servidor cuando el jugador usa el objeto.
        /// Aquí va la lógica real del objeto (spawnear un proyectil, aplicar un buff...).
        /// </summary>
        public abstract void ServerUse(PlayerController user, ItemData item);

        /// <summary>
        /// Igual, sabiendo si lo ha soltado hacia atrás (stick hacia atrás mientras apuntaba).
        /// Por defecto da igual: los objetos que no se lanzan no lo sobrescriben.
        /// </summary>
        public virtual void ServerUse(PlayerController user, ItemData item, bool dropBehind) => ServerUse(user, item);

        /// <summary>Igual, lanzándolo a un punto elegido con Apuntar. Por defecto el punto da igual.</summary>
        public virtual void ServerUseAt(PlayerController user, ItemData item, Vector3 target) => ServerUse(user, item);

        /// <summary>
        /// Metros alrededor del jugador hasta los que Apuntar puede mover el punto de caída.
        /// 0 = este objeto no se apunta (Apuntar no hace nada y el stick sigue moviendo al jugador).
        /// </summary>
        public virtual float MaxAimRange => 0f;

        /// <summary>
        /// Si ahora se puede usar. Lo comprueban el dueño (al pulsar Usar: si no, no apunta y avisa con
        /// PlayerController.ItemUseRefused) y el servidor (no lo gasta). Por defecto, siempre.
        /// </summary>
        public virtual bool CanUse(PlayerController user) => true;

        /// <summary>
        /// Si usarlo lo gasta (lo quita del inventario). false = se queda en la mano tras usarlo (p. ej. las palomitas:
        /// se encienden y hay que pasarlas pegando). Por defecto, sí.
        /// </summary>
        public virtual bool ConsumeOnUse => true;

        /// <summary>
        /// Solo servidor, justo ANTES de <see cref="ServerUse(PlayerController, ItemData, bool)"/>: si este uso lo gasta.
        /// Por defecto <see cref="ConsumeOnUse"/>; el extintor solo se gasta con el disparo que vacía el depósito.
        /// </summary>
        public virtual bool ConsumesOnUse(PlayerController user) => ConsumeOnUse;

        /// <summary>
        /// Asistencia de apuntado contra rivales: el toque rápido va al rival más cercano y, apuntando a mano, el punto
        /// se pega a ellos. false = el toque usa el punto por defecto (p. ej. el muro de espuma, delante) y sin imán.
        /// </summary>
        public virtual bool AimAssist => true;

        /// <summary>
        /// Uso continuo (el extintor): mientras se mantiene el botón se apunta a mano y se va usando sin soltar
        /// (PlayerController manda <see cref="ServerSprayAt"/> cada vez que el punto avanza); al soltar no pasa nada más.
        /// </summary>
        public virtual bool ContinuousUse => false;

        /// <summary>Uso continuo: separación mínima entre usos seguidos (m) y tiempo mínimo entre ellos (s).</summary>
        public virtual float SpraySpacing => 0.5f;
        public virtual float SprayInterval => 0.08f;

        /// <summary>Uso continuo, solo servidor: un «trozo» en <paramref name="target"/>. true = se ha gastado del todo.</summary>
        public virtual bool ServerSprayAt(PlayerController user, ItemData item, Vector3 target) => false;

        /// <summary>
        /// Para el apuntado (solo visual, en el dueño): dónde cae de verdad lo que sale hacia <paramref name="target"/>
        /// (en el suelo), su radio y si algo se interpone (entonces cae delante del obstáculo). PlayerItemHandler
        /// dibuja una línea recta y un círculo de ese radio en lugar del arco y el anillo de caída.
        /// </summary>
        public virtual bool TryGetSprayPreview(PlayerController user, Vector3 target, out Vector3 point,
            out float radius, out bool blocked)
        {
            point = Vector3.zero;
            radius = 0f;
            blocked = false;
            return false;
        }

        /// <summary>
        /// UI propia del objeto mientras está equipado (solo el dueño humano), p. ej. el manómetro del extintor.
        /// PlayerItemHandler la crea una vez y le pasa el jugador (<see cref="IItemHud"/>).
        /// </summary>
        public virtual GameObject OwnerHudPrefab => null;

        /// <summary>
        /// Gravedad que se aplica al dibujar el arco de apuntado (1 = la normal, 0 = va en línea recta, p. ej. el tomate).
        /// </summary>
        public virtual float ThrowGravityScale => 1f;

        /// <summary>
        /// Para el arco de apuntado (solo visual, en el dueño): desde dónde y con qué velocidad saldría el objeto.
        /// false = no se lanza (no se dibuja arco).
        /// </summary>
        public virtual bool TryGetThrow(PlayerController user, bool dropBehind, out Vector3 spawnPosition, out Vector3 velocity)
        {
            spawnPosition = velocity = Vector3.zero;
            return false;
        }

        /// <summary>
        /// Igual que <see cref="TryGetThrow"/>, para que caiga en <paramref name="target"/> (se ajusta al alcance).
        /// Lo usan el servidor y el arco de apuntado: siempre coinciden.
        /// </summary>
        /// <summary>
        /// Segundos que tarda en caer en <paramref name="target"/> (para que el autoapuntado se adelante al rival).
        /// false = este objeto no se lanza.
        /// </summary>
        public virtual bool TryGetFlightTime(PlayerController user, Vector3 target, out float flightTime)
        {
            flightTime = 0f;
            return false;
        }

        public virtual bool TryGetThrowAt(PlayerController user, Vector3 target, out Vector3 spawnPosition, out Vector3 velocity)
        {
            spawnPosition = velocity = Vector3.zero;
            return false;
        }
    }
}
