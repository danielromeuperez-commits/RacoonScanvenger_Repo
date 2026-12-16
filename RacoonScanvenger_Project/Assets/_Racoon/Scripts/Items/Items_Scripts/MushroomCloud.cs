using Racoon.Feedback;
using Racoon.Player;
using Racoon.VFX;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Hongo lanzado y su nube tóxica. Vuela como el plátano (física del SERVIDOR, NetworkTransform a los clientes) y al
    /// tocar el suelo o a un jugador revienta: se queda quieto y durante <see cref="cloudDuration"/> segundos invierte los
    /// controles a quien esté dentro de <see cref="cloudRadius"/> (se renueva mientras siga dentro y le dura
    /// <see cref="invertDuration"/> al salir). También a quien lo lanzó (affectsThrower); con el chile, a nadie.
    /// A quien está dentro, además, su cámara se distorsiona con aberración cromática (PlayerCameraFX, «hongo»).
    /// Visual: humo VOLUMÉTRICO como el de los pasos (ToonSmoke + M_VFX_ToonSmoke): puffs de burbujas verdes (y alguno
    /// morado) que no paran de salir dentro del radio, suben despacio y se rompen; y un anillo fino en el suelo con el
    /// radio (todo local).
    /// </summary>
    public class MushroomCloud : NetworkBehaviour
    {
        [Header("Nube")]
        [SerializeField, Min(0.5f)] float cloudRadius = 2.2f;
        [SerializeField, Min(0.5f)] float cloudDuration = 6f;
        [Tooltip("Segundos de controles invertidos (se renueva mientras está dentro).")]
        [SerializeField, Min(0.5f)] float invertDuration = 3f;
        [Tooltip("Revienta solo si en este tiempo no ha tocado nada.")]
        [SerializeField, Min(0.5f)] float maxFlightTime = 3f;
        [Tooltip("¿Le afecta a quien lo lanzó?")]
        [SerializeField] bool affectsThrower = true;
        [Tooltip("PF_ItemStatusAura: los remolinos a los pies de quien está mareado.")]
        [SerializeField] NetworkObject statusAuraPrefab;

        [Header("Visual")]
        [Tooltip("Hijo con la malla del hongo (se esconde al reventar).")]
        [SerializeField] Transform visual;
        [Tooltip("M_VFX_ToonSmoke (el humo de los pasos). Sin él no sale el humo.")]
        [SerializeField] Material smokeMaterial;
        [Tooltip("M_VFX_ToonFlat. Anillo del suelo con el radio (sin él no sale).")]
        [SerializeField] Material flatMaterial;
        [Tooltip("Color del humo (tono iluminado; las sombras salen solas del material). Mejor claro.")]
        [SerializeField] Color cloudColor = new(0.62f, 0.95f, 0.4f);
        [Tooltip("Color de los puffs de acento (uno de cada pocos).")]
        [SerializeField] Color cloudTipColor = new(0.82f, 0.62f, 1f);
        [Tooltip("Puffs por segundo mientras dura la nube.")]
        [SerializeField, Min(1f)] float puffsPerSecond = 22f;
        [Tooltip("Tamaño de cada puff (mín, máx; metros).")]
        [SerializeField] Vector2 puffSize = new(0.55f, 1.05f);
        [Tooltip("Segundos que dura cada puff (mín, máx).")]
        [SerializeField] Vector2 puffLifetime = new(1.1f, 1.7f);

        [Header("Sonido (pendiente: arrastra los clips cuando los haya)")]
        [Tooltip("SFX al REVENTAR: «pfffsh» de esporas. Sale de la nube.")]
        [SerializeField] SfxCue burstSfx = new();

        const float TickInterval = 0.2f, FadeTime = 0.6f, ThrowerGraceTime = 0.35f;

        // Servidor
        PlayerController thrower;
        Rigidbody body;
        bool burst;
        float launchTime, burstTime, nextTick;

        // Clientes
        ParticleSystem smoke, accentSmoke;
        MaterialPropertyBlock smokeBlock, accentBlock;
        FlatPiece ring;
        float burstVisualTime = -1f, emitDebt;
        Vector3 burstPoint;

        void Awake()
        {
            body = GetComponent<Rigidbody>();
            if (visual == null) visual = transform;
        }

        public override void OnNetworkSpawn()
        {
            launchTime = Time.time;
            if (!IsServer && body != null) body.isKinematic = true;
        }

        public override void OnDestroy()
        {
            // El humo que ya está en el aire termina de deshacerse aunque la nube ya no exista.
            ReleaseSmoke(smoke);
            ReleaseSmoke(accentSmoke);
            if (ring != null && ring.Transform != null) Destroy(ring.Transform.gameObject);
            base.OnDestroy();
        }

        void ReleaseSmoke(ParticleSystem system)
        {
            if (system == null) return;
            system.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            Destroy(system.gameObject, puffLifetime.y + 0.5f);
        }

        public float CloudRadius => cloudRadius;

        /// <summary>Solo servidor. La nube está reventada y aún invierte los controles de <paramref name="player"/>.</summary>
        public bool IsDangerFor(PlayerController player) =>
            IsSpawned && burst && Time.time - burstTime <= cloudDuration && (affectsThrower || player != thrower);

        /// <summary>Solo servidor. Quién lo ha lanzado (su propia nube también le afecta si affectsThrower).</summary>
        public void ServerSetThrower(PlayerController player)
        {
            if (IsServer) thrower = player;
        }

        void OnCollisionEnter(Collision collision) => HandleContact(collision);

        // Apoyado encima de un mueble sin un choque nuevo (salto bloqueado): sigue intentando bajar.
        void OnCollisionStay(Collision collision) => HandleContact(collision);

        void FixedUpdate()
        {
            if (IsServer && !burst) Bounce.TrackVelocity();
        }

        ItemFurnitureBounce bounce;
        ItemFurnitureBounce Bounce => bounce ??= new ItemFurnitureBounce(body);

        void HandleContact(Collision collision)
        {
            if (!IsServer || burst) return;

            // Recién lanzado no revienta contra quien lo lanza (le saldría la nube en la cara al soltarlo).
            PlayerController touched = collision.collider.GetComponentInParent<PlayerController>();
            if (touched != null && touched == thrower && Time.time - launchTime < ThrowerGraceTime) return;


            // Contra un jugador o una pared revienta como siempre. Encima de un mueble (estantería, puesto...) no: da
            // saltitos en la misma dirección hasta llegar al suelo y revienta allí, donde la nube alcanza a la gente.
            if (collision.collider.GetComponentInParent<PlayerController>() == null)
            {
                for (int i = 0; i < collision.contactCount; i++)
                {
                    ContactPoint contact = collision.GetContact(i);
                    if (contact.normal.y < 0.5f) continue;
                    if (Bounce.TryBounce(contact.point, collision.collider))
                    {
                        launchTime = Time.time;   // que no reviente en el aire entre salto y salto
                        return;
                    }
                    break;
                }
            }

            ServerBurst();
        }

        void ServerBurst()
        {
            burst = true;
            burstTime = Time.time;
            if (body != null)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.isKinematic = true;
            }

            // La nube se apoya en el suelo que haya debajo (no en la cabeza de un jugador si ha reventado contra él).
            Vector3 point = transform.position;
            float best = float.MaxValue;
            foreach (RaycastHit hit in Physics.RaycastAll(point + Vector3.up * 0.5f, Vector3.down, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (hit.distance >= best || hit.collider.GetComponentInParent<PlayerController>() != null ||
                    hit.collider.GetComponentInParent<MushroomCloud>() == this) continue;
                best = hit.distance;
                point = hit.point;
            }
            transform.SetPositionAndRotation(point, Quaternion.identity);
            BurstRpc(point, thrower != null ? thrower.NetworkObjectId : ulong.MaxValue);
        }

        void Update()
        {
            if (!IsSpawned) return;

            if (IsServer)
            {
                if (!burst && Time.time - launchTime > maxFlightTime) ServerBurst();

                if (burst && Time.time >= nextTick)
                {
                    nextTick = Time.time + TickInterval;
                    ServerAffectPlayers();
                }

                if (burst && Time.time - burstTime > cloudDuration + FadeTime)
                    NetworkObject.Despawn(true);
            }

            UpdateCloudVisual();
        }

        void ServerAffectPlayers()
        {
            if (Time.time - burstTime > cloudDuration) return;
            Vector3 center = transform.position;
            foreach (PlayerController player in FindObjectsByType<PlayerController>(FindObjectsSortMode.None))
            {
                if (!player.IsSpawned || (!affectsThrower && player == thrower) || player.IsChiliActive) continue;
                Vector3 offset = player.transform.position - center;
                if (Mathf.Abs(offset.y) > 2f || Vector3.ProjectOnPlane(offset, Vector3.up).sqrMagnitude > cloudRadius * cloudRadius) continue;

                // Solo se reenvía cuando le queda poco (no un RPC cada tick).
                if (player.ControlsInvertedRemaining < invertDuration - 0.5f)
                {
                    player.ServerApplyInvertControls(invertDuration);
                    ItemStatusAura.ServerShow(statusAuraPrefab, player, ItemStatusAura.Kind.Inverted);
                }
            }
        }

        // ---------------- Visual (todos los clientes) ----------------

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void BurstRpc(Vector3 point, ulong throwerId)
        {
            burstPoint = point;
            burstVisualTime = Time.time;
            foreach (Renderer r in visual.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            burstSfx.Play(point);
            // Aterriza: "puff" humeante para quien esté cerca (más flojo con la distancia y hacia su lado) y, aunque
            // esté lejos, para quien la lanzó (confirma que ha caído).
            PlayerController throwerPlayer = throwerId != ulong.MaxValue &&
                NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(throwerId, out NetworkObject found)
                ? found.GetComponent<PlayerController>() : null;
            Racoon.Feedback.Vibration.Haptics.PlayNear(point, Racoon.Feedback.Vibration.HapticPresets.MushroomPuff, 8f, 1f, throwerPlayer);
            if (throwerPlayer != null)
                Racoon.Feedback.Vibration.Haptics.Play(throwerPlayer, Racoon.Feedback.Vibration.HapticPresets.MushroomPuff, 0.8f,
                    Racoon.Feedback.Vibration.Haptics.PanFrom(throwerPlayer.transform, point));
            BuildCloud();
        }

        void BuildCloud()
        {
            if (smokeMaterial != null)
            {
                smoke = ToonSmoke.CreateSystem("MushroomSmoke", null, smokeMaterial, ToonSmoke.CloudMeshes, true, 256);
                accentSmoke = ToonSmoke.CreateSystem("MushroomSmokeAccent", null, smokeMaterial, ToonSmoke.CloudMeshes, true, 64);
                foreach (ParticleSystem system in new[] { smoke, accentSmoke })
                {
                    ParticleSystem.MainModule main = system.main;
                    main.gravityModifier = -0.04f; // Sube muy despacio.
                    ParticleSystem.LimitVelocityOverLifetimeModule limit = system.limitVelocityOverLifetime;
                    limit.drag = 2.5f;
                }
                ToonSmoke.ApplyColor(smoke, ref smokeBlock, cloudColor);
                ToonSmoke.ApplyColor(accentSmoke, ref accentBlock, cloudTipColor);

                // Bocanada inicial: sale de golpe hacia fuera.
                for (int i = 0; i < 26; i++) EmitPuff(true);
            }

            if (flatMaterial != null)
            {
                Color outline = new(0.12f, 0.1f, 0.18f);
                ring = new FlatPiece("CloudRing", null, FlatMeshes.Arc(1f, 0f, 360f, 0.04f, 0f, 64), flatMaterial)
                    .Colors(cloudColor, cloudColor, outline);
                ring.Visible = true;
            }
        }

        void EmitPuff(bool burstOut)
        {
            ParticleSystem system = Random.value < 0.2f ? accentSmoke : smoke;
            if (system == null) return;

            Vector2 disc = Random.insideUnitCircle * cloudRadius * 0.8f;
            Vector3 offset = new(disc.x, 0f, disc.y);
            float size = Random.Range(puffSize.x, puffSize.y) * (burstOut ? 0.8f : 1f);
            ParticleSystem.EmitParams emit = new()
            {
                applyShapeToPosition = false,
                // Apoyados en el suelo, un poco más altos hacia el centro (forma de cúpula).
                position = burstPoint + offset * (burstOut ? 0.35f : 1f) +
                           Vector3.up * (size * 0.35f + (1f - disc.magnitude / cloudRadius) * 0.35f),
                velocity = burstOut
                    ? (offset.normalized * Random.Range(2.5f, 4.5f) + Vector3.up * Random.Range(0.3f, 1.2f))
                    : (Random.insideUnitSphere * 0.25f + Vector3.up * Random.Range(0.1f, 0.4f)),
                startSize = size,
                startLifetime = Random.Range(puffLifetime.x, puffLifetime.y),
            };
            system.Emit(emit, 1);
        }

        void UpdateCloudVisual()
        {
            if (burstVisualTime < 0f) return;
            float age = Time.time - burstVisualTime;

            // Deja de salir humo a tiempo para que la nube se haya deshecho cuando acaba (no se corta de golpe).
            if (age < cloudDuration - puffLifetime.x)
            {
                emitDebt += puffsPerSecond * Time.deltaTime;
                while (emitDebt >= 1f)
                {
                    emitDebt -= 1f;
                    EmitPuff(false);
                }
            }

            if (ring != null)
            {
                float grow = FlatFx.OutBack(Mathf.Clamp01(age / 0.35f), 1.6f);
                float fade = 1f - Mathf.Clamp01((age - cloudDuration) / FadeTime);
                ring.Transform.SetPositionAndRotation(burstPoint + Vector3.up * 0.03f, Quaternion.identity);
                ring.Transform.localScale = Vector3.one * cloudRadius * grow * fade;
            }
        }
    }
}
