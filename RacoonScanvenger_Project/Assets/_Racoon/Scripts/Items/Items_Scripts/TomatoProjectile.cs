using Racoon.Feedback;
using Racoon.Player;
using Racoon.VFX;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Tomate en vuelo. El SERVIDOR lo mueve en línea recta (sin física: un SphereCast por paso) y decide contra qué
    /// choca; los clientes ven la posición por NetworkTransform y reciben un RPC para los efectos:
    ///  - Contra un rival: «splat», un empujón corto (se tambalea un instante, mucho menos que el plátano) y, en la
    ///    pantalla de ese rival, manchas de tomate que tapan entre el 35 y el 65 % (<see cref="TomatoSplatOverlay"/>).
    ///    Un rival en i-frames de dash lo esquiva (el tomate le atraviesa).
    ///  - Contra el escenario: mancha roja plana pegada a la superficie que se encoge al rato.
    /// A quien lo lanza nunca le da. Placeholder: esfera roja (hijo <see cref="visual"/>) y manchas planas M_VFX_ToonFlat.
    /// </summary>
    public class TomatoProjectile : NetworkBehaviour
    {
        [Header("Vuelo")]
        [Tooltip("Radio del tomate para los choques (metros).")]
        [SerializeField, Min(0.01f)] float radius = 0.18f;

        [Tooltip("Metros que recorre antes de caer y desaparecer si no choca con nada.")]
        [SerializeField, Min(1f)] float maxDistance = 22f;

        [Tooltip("Capas con las que choca.")]
        [SerializeField] LayerMask hitMask = Physics.DefaultRaycastLayers;

        [Header("Golpe al rival (mucho más flojo que el plátano)")]
        [Tooltip("Empujón hacia donde iba el tomate (m/s). Sin quedarse tirado ni machacar botones.")]
        [SerializeField, Min(0f)] float knockSpeed = 4.5f;
        [Tooltip("Segundos que se tambalea (HitStun corto). El plátano lo tumba ~2 s y hay que machacar Dash.")]
        [SerializeField, Min(0f)] float knockStun = 0.35f;

        [Header("Manchas en la pantalla del rival")]
        [Tooltip("PF_UI_TomatoSplat (Canvas Screen Space - Camera por debajo del HUD + TomatoSplatOverlay).")]
        [SerializeField] TomatoSplatOverlay splatOverlayPrefab;

        [Header("Visual")]
        [Tooltip("Hijo con la malla (gira en el aire y se esconde al chocar).")]
        [SerializeField] Transform visual;

        [Tooltip("Vueltas por segundo en el aire.")]
        [SerializeField, Min(0f)] float spinTurnsPerSecond = 2f;

        [Tooltip("M_VFX_ToonFlat. Mancha en el escenario al chocar (sin él no sale).")]
        [SerializeField] Material flatMaterial;

        [SerializeField] Color splatColor = new(0.85f, 0.1f, 0.08f);

        [Tooltip("Radio de la mancha que deja en el escenario (metros).")]
        [SerializeField, Min(0.05f)] float worldSplatRadius = 0.45f;

        [Tooltip("Segundos que dura la mancha del escenario antes de encogerse.")]
        [SerializeField, Min(0f)] float worldSplatTime = 3f;

        [Header("Sonido (pendiente: arrastra los clips cuando los haya)")]
        [Tooltip("SFX al ESTAMPARSE (contra un rival o contra el escenario): «splash» húmedo. Sale del impacto.")]
        [SerializeField] SfxCue splatSfx = new();

        // Como la banana: espera a despawnear para que el RPC de efectos llegue antes que la desaparición.
        const float DespawnDelay = 0.25f;
        const int MaxHits = 8;
        static readonly RaycastHit[] hitBuffer = new RaycastHit[MaxHits];

        // Servidor
        PlayerController thrower;
        Vector3 velocity;
        float travelled;
        bool launched, consumed;

        // Clientes
        MeshRenderer visualRenderer;
        bool hiddenVisual;

        void Awake()
        {
            if (visual == null) visual = transform;
            visualRenderer = visual.GetComponentInChildren<MeshRenderer>();
        }

        /// <summary>Solo servidor. Quién lo lanza (nunca le da a él) y con qué velocidad sale.</summary>
        public void ServerLaunch(PlayerController user, Vector3 launchVelocity)
        {
            if (!IsServer) return;
            thrower = user;
            velocity = launchVelocity;
            launched = true;
        }

        void FixedUpdate()
        {
            if (!IsServer || !launched || consumed) return;

            Vector3 step = velocity * Time.fixedDeltaTime;
            float distance = step.magnitude;
            if (distance < 0.0001f) return;
            Vector3 direction = step / distance;
            Vector3 from = transform.position;

            if (TryFindHit(from, direction, distance, out RaycastHit hit, out PlayerController victim))
            {
                // Si empieza ya tocando algo, el SphereCast no da punto: usamos la posición actual.
                Vector3 point = hit.distance <= 0f && hit.point == Vector3.zero ? from : hit.point;
                Vector3 normal = hit.normal.sqrMagnitude > 0.01f ? hit.normal : -direction;
                consumed = true;
                transform.position = victim != null ? point : from + direction * hit.distance;
                if (victim != null)
                {
                    Vector3 push = Vector3.ProjectOnPlane(direction, Vector3.up).normalized * knockSpeed;
                    victim.ServerApplyItemKnock(push, knockStun);
                }
                SplatRpc(point, normal, victim != null ? victim.NetworkObjectId : ulong.MaxValue, true,
                    thrower != null ? thrower.NetworkObjectId : ulong.MaxValue);
                Invoke(nameof(DespawnNow), DespawnDelay);
                return;
            }

            transform.position = from + step;
            transform.rotation = Quaternion.LookRotation(direction);
            travelled += distance;

            if (travelled >= maxDistance)
            {
                // Se cae sin chocar con nada: desaparece con un «plof» en el aire.
                consumed = true;
                SplatRpc(transform.position, -direction, ulong.MaxValue, false, ulong.MaxValue);
                Invoke(nameof(DespawnNow), DespawnDelay);
            }
        }

        // El choque válido más cercano: ni quien lo lanza ni un rival esquivando con el dash.
        bool TryFindHit(Vector3 from, Vector3 direction, float distance, out RaycastHit best, out PlayerController victim)
        {
            best = default;
            victim = null;
            // Con triggers: el Hit Collider del jugador (trigger, más grande que su cápsula) también cuenta; los demás no.
            int count = Physics.SphereCastNonAlloc(from, radius, direction, hitBuffer, distance, hitMask, QueryTriggerInteraction.Collide);
            float bestDistance = float.MaxValue;
            bool found = false;

            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hitBuffer[i];
                if (hit.collider == null || hit.distance >= bestDistance) continue;

                PlayerController player = hit.collider.GetComponentInParent<PlayerController>();
                if (hit.collider.isTrigger && player == null) continue;
                if (player != null && (player == thrower || player.IsInvulnerable)) continue;

                bestDistance = hit.distance;
                best = hit;
                victim = player;
                found = true;
            }

            return found;
        }

        void Update()
        {
            if (!IsSpawned || hiddenVisual || visual == transform) return;
            if (spinTurnsPerSecond > 0f)
                visual.Rotate(Vector3.right, spinTurnsPerSecond * 360f * Time.deltaTime, Space.Self);
        }

        // ---------------- Efectos (todos los clientes) ----------------

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void SplatRpc(Vector3 point, Vector3 normal, ulong victimId, bool stick, ulong throwerId)
        {
            hiddenVisual = true;
            if (visualRenderer != null)
            {
                // Unos trocitos salen despedidos.
                for (int i = 0; i < 4; i++)
                {
                    Vector3 bounce = (normal + Random.insideUnitSphere * 0.8f).normalized * Random.Range(1.5f, 3f) + Vector3.up * 2f;
                    FlyAwayDebris debris = FlyAwayDebris.Spawn(visualRenderer, bounce, 540f, 0.45f);
                    if (debris != null) debris.transform.localScale *= Random.Range(0.35f, 0.6f);
                }
                visualRenderer.enabled = false;
            }

            splatSfx.Play(point);

            PlayerController victim = victimId != ulong.MaxValue &&
                                      NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(victimId, out NetworkObject found)
                ? found.GetComponent<PlayerController>()
                : null;

            if (victim != null)
            {
                // Solo la pantalla del que ha recibido el tomatazo (con la pantalla compartida, ninguna: tapar la
                // pantalla de todos por el tomatazo de uno no vale). La vibración, a su mando.
                if (victim.OwnsScreenEffects) TomatoSplatOverlay.Show(splatOverlayPrefab);
                Racoon.Feedback.Vibration.Haptics.Play(victim, Racoon.Feedback.Vibration.HapticPresets.TomatoSplat);
                // Quien lo ha lanzado nota que ha acertado (en su mando, a la vez que el «plof»).
                if (throwerId != ulong.MaxValue && NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(throwerId, out NetworkObject throwerObject) &&
                    throwerObject.TryGetComponent(out PlayerController throwerPlayer))
                    Racoon.Feedback.Vibration.Haptics.Play(throwerPlayer, Racoon.Feedback.Vibration.HapticPresets.TomatoConfirm);
                return;
            }

            if (stick) SpawnWorldSplat(point, normal);
        }

        // Mancha roja plana pegada a la superficie; se queda un rato y se encoge (no es de red: cada cliente la suya).
        void SpawnWorldSplat(Vector3 point, Vector3 normal)
        {
            if (flatMaterial == null) return;

            var root = new GameObject("TomatoSplat (FX)");
            root.transform.SetPositionAndRotation(point + normal * 0.02f,
                Quaternion.LookRotation(-normal) * Quaternion.Euler(0f, 0f, Random.Range(0f, 360f)));
            var piece = new FlatPiece("Splat", root.transform, FlatMeshes.Splat(Random.Range(0, 9999)), flatMaterial)
                .Colors(splatColor, Color.Lerp(splatColor, Color.white, 0.25f), splatColor * 0.6f);
            piece.Visible = true;
            root.AddComponent<TomatoWorldSplat>().Play(piece.Transform, worldSplatRadius, worldSplatTime);
        }

        void DespawnNow()
        {
            if (NetworkObject != null && NetworkObject.IsSpawned)
                NetworkObject.Despawn(true);
        }
    }
}
