using UnityEngine;

namespace Racoon.Player
{
    /// <summary>
    /// Traduce el PlayerState replicado a parámetros del Animator. Se ejecuta en TODOS los clientes,
    /// así que no hace falta NetworkAnimator.
    ///
    /// Parámetros esperados en el Animator Controller (ACO_Racoon):
    ///  - "State" (int): valor de PlayerState (0 Idle, 1 Walk, 2 Run, 10 Interact, 11 SwitchItem, 12 Punch,
    ///    13 UseItem, 14 HitStun (golpe ligero), 15 Dash, 16 Knockdown (golpe fuerte), 17 Downed (aturdido por objeto))
    ///  - "ActionStart" (trigger): acciones de tren superior (Interact, Punch, UseItem), se pueden hacer andando
    ///  - "BodyAction" (trigger): acciones de cuerpo entero (Dash, HitStun, Knockdown, Downed)
    ///  - "Speed" (float): velocidad horizontal normalizada 0-1 (1 = correr)
    ///  - "SackSize" (float): llenado de la bolsa 0-1; elige la variante de la cola (pequeño / normal / grande)
    /// Si falta algún parámetro, simplemente se ignora.
    ///
    /// También ajusta los blend shapes del saco: vacío = Saco_Pequeno, mitad = forma base, lleno = Saco_Grande.
    /// </summary>
    public class PlayerAnimatorDriver : MonoBehaviour
    {
        [SerializeField] PlayerController controller;
        [SerializeField] Animator animator;
        [Tooltip("Origen del peso de la bolsa. Si está vacío se busca en el jugador.")]
        [SerializeField] PlayerLoot loot;
        [SerializeField] string stateParameter = "State";
        [SerializeField] string actionTriggerParameter = "ActionStart";
        [SerializeField] string bodyActionTriggerParameter = "BodyAction";
        [SerializeField] string speedParameter = "Speed";
        [SerializeField] string sackSizeParameter = "SackSize";
        [Tooltip("Velocidad (m/s) que equivale a Speed = 1. Pon aquí la velocidad de correr.")]
        [SerializeField] float fullSpeed = 6.5f;
        [SerializeField] float speedDampTime = 0.1f;

        [Header("Capa de tren superior")]
        [Tooltip("Capa con las acciones de brazos (golpe, lanzar, coger). Solo pesa mientras hay una acción; " +
                 "si pesara siempre, su estado vacío congelaría el torso al andar.")]
        [SerializeField] string upperBodyLayer = "UpperBody";
        [SerializeField] string upperBodyIdleState = "Empty";
        [Tooltip("Segundos que tarda la capa en entrar o salir.")]
        [SerializeField] float upperBodyFadeTime = 0.1f;

        [Header("Inclinación con la inercia")]
        [Tooltip("Se inclina hacia delante al acelerar, hacia atrás al frenar y hacia dentro en las curvas. " +
                 "Vacío = el transform del Animator (el modelo).")]
        [SerializeField] Transform leanTransform;
        [Tooltip("Grados por cada m/s² de aceleración.")]
        [SerializeField] float leanPerAcceleration = 0.45f;
        [Tooltip("Inclinación máxima (grados).")]
        [SerializeField] float maxLean = 9f;
        [Tooltip("Suavizado de la velocidad medida (s): filtra los saltos de la interpolación de red.")]
        [SerializeField] float leanVelocitySmoothTime = 0.08f;
        [Tooltip("Suavizado de la inclinación (s).")]
        [SerializeField] float leanSmoothTime = 0.12f;

        [Header("Saco")]
        [SerializeField] string smallSackBlendShape = "Saco_Pequeno";
        [SerializeField] string bigSackBlendShape = "Saco_Grande";
        [Tooltip("Segundos que tarda el saco (y la cola) en adaptarse al nuevo peso.")]
        [SerializeField] float sackSmoothTime = 0.25f;
        [Tooltip("Curva del llenado: >1 hace que el saco crezca despacio al principio y llegue al tope más tarde.")]
        [SerializeField, Min(0.1f)] float sackFillExponent = 1.3f;

        int stateHash, actionHash, bodyActionHash, speedHash, sackHash;
        bool hasState, hasAction, hasBodyAction, hasSpeed, hasSack;
        Vector3 lastPosition;

        int upperLayerIndex = -1, upperIdleHash;
        float upperWeight;

        Quaternion leanBaseRotation;
        Vector3 leanBasePosition;

        /// <summary>
        /// Temblor de todo el modelo (0 = quieto, 1 = muy fuerte), encima de la inclinación. Lo pone quien lo provoca
        /// cada frame (p. ej. PlayerAlarmStuck: el despertador pegado). Lo ven todos los clientes.
        /// </summary>
        public float Shake { get; set; }
        /// <summary>Temblor por rociar con el extintor (PlayerFoamFX). Aparte del otro: manda el más fuerte.</summary>
        public float SprayShake { get; set; }
        /// <summary>Grados que se echa hacia delante (+) o hacia atrás (-), encima de la inclinación (PlayerFoamFX).</summary>
        public float LeanOffset { get; set; }
        float shownLeanOffset;
        Vector3 smoothedVelocity, smoothedVelocityRef, previousVelocity;
        Vector2 lean, leanRef;

        SkinnedMeshRenderer sackRenderer;
        int smallSackIndex = -1, bigSackIndex = -1;
        float sackSize, sackVelocity;

        void Reset()
        {
            controller = GetComponentInParent<PlayerController>();
            animator = GetComponentInChildren<Animator>();
            loot = GetComponentInParent<PlayerLoot>();
        }

        void Awake()
        {
            stateHash = Animator.StringToHash(stateParameter);
            actionHash = Animator.StringToHash(actionTriggerParameter);
            bodyActionHash = Animator.StringToHash(bodyActionTriggerParameter);
            speedHash = Animator.StringToHash(speedParameter);
            sackHash = Animator.StringToHash(sackSizeParameter);
            if (loot == null) loot = controller.GetComponent<PlayerLoot>();
            if (leanTransform == null && animator != null && animator.transform != controller.transform) leanTransform = animator.transform;
            if (leanTransform != null)
            {
                leanBaseRotation = leanTransform.localRotation;
                leanBasePosition = leanTransform.localPosition;
            }

            if (animator == null || animator.runtimeAnimatorController == null) return;
            foreach (AnimatorControllerParameter parameter in animator.parameters)
            {
                if (parameter.nameHash == stateHash) hasState = true;
                else if (parameter.nameHash == actionHash) hasAction = true;
                else if (parameter.nameHash == bodyActionHash) hasBodyAction = true;
                else if (parameter.nameHash == speedHash) hasSpeed = true;
                else if (parameter.nameHash == sackHash) hasSack = true;
            }

            upperLayerIndex = animator.GetLayerIndex(upperBodyLayer);
            upperIdleHash = Animator.StringToHash(upperBodyIdleState);
            if (upperLayerIndex > 0) animator.SetLayerWeight(upperLayerIndex, 0f);

            foreach (SkinnedMeshRenderer skinned in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (skinned.sharedMesh == null) continue;
                int small = skinned.sharedMesh.GetBlendShapeIndex(smallSackBlendShape);
                int big = skinned.sharedMesh.GetBlendShapeIndex(bigSackBlendShape);
                if (small < 0 && big < 0) continue;
                sackRenderer = skinned;
                smallSackIndex = small;
                bigSackIndex = big;
                break;
            }
        }

        void OnEnable()
        {
            lastPosition = controller.transform.position;
            sackSize = TargetSackSize;
            controller.ActionStarted += OnActionStarted;
            controller.onHitReceived.AddListener(OnHitReceived);
        }

        void OnDisable()
        {
            controller.ActionStarted -= OnActionStarted;
            controller.onHitReceived.RemoveListener(OnHitReceived);
            EndFreeze();
        }

        // ---------------- Congelado del impacto ----------------
        //
        // Al conectar un golpe, la animación del que pega y la del que recibe se paran un instante (solo ellos dos, el
        // resto del juego sigue): el impacto «pesa» sin el tirón de un hitstop global y funciona también en online.

        [Header("Impacto")]
        [Tooltip("Segundos que se congela la animación del atacante y la víctima al conectar un golpe (0 = nada).")]
        [SerializeField, Range(0f, 0.2f)] float hitFreezeTime = 0.06f;
        [Tooltip("Congelado con el golpe fuerte (derribo o cargado).")]
        [SerializeField, Range(0f, 0.25f)] float heavyHitFreezeTime = 0.1f;

        float freezeUntil = -1f;
        float speedBeforeFreeze = 1f;
        bool frozen;

        void OnHitReceived(PlayerController attacker)
        {
            bool heavy = controller.State == PlayerState.Knockdown || controller.LastHitWasCharged;
            float time = heavy ? heavyHitFreezeTime : hitFreezeTime;
            Freeze(time);
            if (attacker != null)
            {
                PlayerAnimatorDriver other = attacker.GetComponentInChildren<PlayerAnimatorDriver>();
                if (other != null) other.Freeze(time);
            }
        }

        /// <summary>Para la animación de este personaje <paramref name="seconds"/> segundos (reales).</summary>
        public void Freeze(float seconds)
        {
            if (animator == null || seconds <= 0f) return;
            if (!frozen)
            {
                speedBeforeFreeze = animator.speed;
                frozen = true;
            }
            animator.speed = 0f;
            freezeUntil = Mathf.Max(freezeUntil, Time.unscaledTime + seconds);
        }

        void EndFreeze()
        {
            if (!frozen) return;
            frozen = false;
            if (animator != null) animator.speed = speedBeforeFreeze;
        }

        float TargetSackSize => loot != null
            // Lleno del todo con la bolsa llena (BagCapacity de PlayerLoot), no con el peso máximo, que llega antes.
            ? Mathf.Pow(loot.BagFillNormalized, sackFillExponent)
            : 0f;

        void OnActionStarted(PlayerState action)
        {
            if (animator == null) return;
            // El estado tiene que estar puesto antes que el trigger: las transiciones comprueban los dos a la vez.
            if (hasState) animator.SetInteger(stateHash, (int)action);

            switch (action)
            {
                case PlayerState.Interact:
                case PlayerState.Punch:
                case PlayerState.UseItem:
                    if (hasAction) animator.SetTrigger(actionHash);
                    break;
                case PlayerState.Dash:
                case PlayerState.HitStun:
                case PlayerState.Knockdown:
                case PlayerState.Downed:
                    if (hasBodyAction) animator.SetTrigger(bodyActionHash);
                    break;
            }
        }

        void Update()
        {
            if (animator == null) return;
            if (frozen && Time.unscaledTime >= freezeUntil) EndFreeze();
            if (hasState) animator.SetInteger(stateHash, (int)controller.State);

            // La velocidad se calcula por desplazamiento, así funciona igual en el dueño y en el rival.
            Vector3 position = controller.transform.position;
            Vector3 delta = position - lastPosition;
            lastPosition = position;
            delta.y = 0f;

            if (hasSpeed && Time.deltaTime > 0f)
                animator.SetFloat(speedHash, delta.magnitude / Time.deltaTime / fullSpeed, speedDampTime, Time.deltaTime);
            if (Time.deltaTime > 0f) UpdateLean(delta / Time.deltaTime);

            sackSize = Mathf.SmoothDamp(sackSize, TargetSackSize, ref sackVelocity, sackSmoothTime);
            if (hasSack) animator.SetFloat(sackHash, sackSize);
            UpdateUpperBodyWeight();
        }

        // Los clips del FBX traen curvas de blend shapes a 0 y el Animator las escribe después de Update:
        // el saco se ajusta aquí, una vez aplicada la animación.
        void LateUpdate() => UpdateSackBlendShapes();

        // Como la velocidad, se mide por desplazamiento: igual en el dueño y en el rival.
        void UpdateLean(Vector3 velocity)
        {
            if (leanTransform == null) return;
            float dt = Time.deltaTime;
            smoothedVelocity = Vector3.SmoothDamp(smoothedVelocity, velocity, ref smoothedVelocityRef, leanVelocitySmoothTime);
            Vector3 acceleration = (smoothedVelocity - previousVelocity) / dt;
            previousVelocity = smoothedVelocity;

            // En los ejes del jugador: z = acelerar/frenar, x = hacia dónde tira la curva.
            Vector3 local = controller.transform.InverseTransformDirection(acceleration);
            Vector2 target = new(
                Mathf.Clamp(local.z * leanPerAcceleration, -maxLean, maxLean),
                Mathf.Clamp(-local.x * leanPerAcceleration, -maxLean, maxLean));
            lean = Vector2.SmoothDamp(lean, target, ref leanRef, leanSmoothTime);

            shownLeanOffset = Mathf.Lerp(shownLeanOffset, LeanOffset, 1f - Mathf.Exp(-14f * dt));

            // Inclinación en el espacio del jugador, encima de la rotación propia del modelo.
            Quaternion shakeRotation = Quaternion.identity;
            Vector3 shakeOffset = Vector3.zero;
            float shaking = Mathf.Max(Shake, SprayShake);
            if (shaking > 0.001f)
            {
                // Vibración rápida y desordenada (dos senos por eje), como algo que no para de sonar.
                float t = Time.time;
                float amount = Mathf.Clamp01(shaking);
                shakeRotation = Quaternion.Euler(
                    (Mathf.Sin(t * 83f) + Mathf.Sin(t * 47f + 1.3f)) * 3.5f * amount,
                    (Mathf.Sin(t * 71f + 0.7f)) * 5f * amount,
                    (Mathf.Sin(t * 97f + 2.1f) + Mathf.Sin(t * 53f)) * 4f * amount);
                shakeOffset = new Vector3(Mathf.Sin(t * 89f), Mathf.Abs(Mathf.Sin(t * 61f)) * 0.6f, Mathf.Sin(t * 77f + 0.4f)) *
                              (0.025f * amount);
            }
            leanTransform.localRotation = Quaternion.Euler(lean.x + shownLeanOffset, 0f, lean.y) * shakeRotation * leanBaseRotation;
            leanTransform.localPosition = leanBasePosition + shakeOffset;
        }

        void UpdateUpperBodyWeight()
        {
            if (upperLayerIndex <= 0) return;
            // Pesa mientras la capa está en una acción o entrando en una; al volver al estado vacío se apaga.
            bool inAction = animator.IsInTransition(upperLayerIndex)
                ? animator.GetNextAnimatorStateInfo(upperLayerIndex).shortNameHash != upperIdleHash
                : animator.GetCurrentAnimatorStateInfo(upperLayerIndex).shortNameHash != upperIdleHash;
            float step = upperBodyFadeTime > 0f ? Time.deltaTime / upperBodyFadeTime : 1f;
            upperWeight = Mathf.MoveTowards(upperWeight, inAction ? 1f : 0f, step);
            animator.SetLayerWeight(upperLayerIndex, upperWeight);
        }

        void UpdateSackBlendShapes()
        {
            if (sackRenderer == null) return;
            // 0 → saco pequeño, 0.5 → forma modelada, 1 → saco grande.
            if (smallSackIndex >= 0)
                sackRenderer.SetBlendShapeWeight(smallSackIndex, Mathf.Clamp01(1f - sackSize * 2f) * 100f);
            if (bigSackIndex >= 0)
                sackRenderer.SetBlendShapeWeight(bigSackIndex, Mathf.Clamp01(sackSize * 2f - 1f) * 100f);
        }
    }
}
