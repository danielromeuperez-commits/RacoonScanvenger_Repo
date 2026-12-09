using Racoon.Player;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Para los objetos lanzados (plátano, hongo) que caen encima de un mueble (estantería, puesto, mostrador...): en vez
    /// de quedarse arriba, donde nadie los pisa, rebotan dando saltitos en la misma dirección en la que iban hasta
    /// llegar al suelo. Solo servidor (la física es suya; los clientes lo ven por NetworkTransform).
    ///
    /// Uso: llamar a <see cref="TrackVelocity"/> en FixedUpdate mientras vuela y, al tocar algo plano,
    /// <see cref="TryBounce"/>: si devuelve true ha rebotado (no aterrizar); si false, está en el suelo.
    /// </summary>
    public sealed class ItemFurnitureBounce
    {
        // Altura sobre el suelo a partir de la cual algo es un mueble y no el suelo.
        const float FloorTolerance = 0.2f;
        const float HopHorizontalSpeed = 2.6f;
        const float HopUpSpeed = 2.8f;
        // Los primeros saltos siguen la dirección del lanzamiento; después, hacia el borde más cercano del mueble.
        const int SameDirectionHops = 3;
        // Tras tantos saltos se rinde y aterriza donde esté (por si algo raro lo tiene atrapado).
        const int MaxHops = 10;
        const float MinTimeBetweenHops = 0.12f;

        static readonly RaycastHit[] hits = new RaycastHit[16];

        readonly Rigidbody body;
        readonly Transform self;
        Vector3 travelDirection;
        int hops;
        float lastHopTime = -99f;

        public ItemFurnitureBounce(Rigidbody body)
        {
            this.body = body;
            self = body != null ? body.transform : null;
        }

        public int Hops => hops;

        /// <summary>Vuelve a empezar (al lanzarlo o golpearlo otra vez).</summary>
        public void Reset()
        {
            hops = 0;
            travelDirection = Vector3.zero;
        }

        /// <summary>FixedUpdate mientras vuela: recuerda hacia dónde iba en horizontal (antes de chocar).</summary>
        public void TrackVelocity()
        {
            if (body == null || body.isKinematic) return;
            Vector3 flat = body.linearVelocity;
            flat.y = 0f;
            if (flat.sqrMagnitude > 0.04f) travelDirection = flat.normalized;
        }

        /// <summary>
        /// Ha tocado una superficie plana en <paramref name="contactPoint"/> (de <paramref name="surface"/>). Si está por
        /// encima del suelo (un mueble), le da un saltito y devuelve true. False = es el suelo (o se ha rendido).
        /// </summary>
        public bool TryBounce(Vector3 contactPoint, Collider surface)
        {
            if (body == null || hops >= MaxHops) return false;
            if (!IsAboveFloor(contactPoint, self)) return false;
            if (Time.time - lastHopTime < MinTimeBetweenHops) return true;   // ya está saltando

            Vector3 direction = travelDirection;
            if (hops >= SameDirectionHops || direction.sqrMagnitude < 0.01f)
            {
                // Hacia fuera del centro del mueble: el borde más cercano.
                Vector3 away = contactPoint - (surface != null ? surface.bounds.center : contactPoint);
                away.y = 0f;
                if (away.sqrMagnitude < 0.0001f)
                {
                    Vector2 random = Random.insideUnitCircle.normalized;
                    away = new Vector3(random.x, 0f, random.y);
                }
                direction = away.normalized;
            }

            hops++;
            lastHopTime = Time.time;
            travelDirection = direction;
            body.linearVelocity = direction * HopHorizontalSpeed + Vector3.up * HopUpSpeed;
            return true;
        }

        /// <summary>
        /// Si debajo de <paramref name="point"/> hay otra superficie bastante más baja (el suelo), el punto está encima
        /// de un mueble. El suelo es lo más bajo que se encuentra mirando hacia abajo.
        /// </summary>
        public static bool IsAboveFloor(Vector3 point, Transform self)
        {
            int count = Physics.RaycastNonAlloc(point + Vector3.up * 0.05f, Vector3.down, hits, 30f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float lowest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                Collider c = hits[i].collider;
                if (c == null) continue;
                if (self != null && c.transform.IsChildOf(self)) continue;
                if (c.GetComponentInParent<PlayerController>() != null) continue;
                lowest = Mathf.Min(lowest, hits[i].point.y);
            }
            return !float.IsPositiveInfinity(lowest) && point.y > lowest + FloorTolerance;
        }
    }
}
