using Racoon.Cameras;
using Racoon.Items;
using System;
using System.Security.Cryptography;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.Events;

namespace Racoon.Player
{
    /// <summary>Qué ha pasado en el frame activo de un puñetazo (lo usa la vibración).</summary>
    public enum PunchOutcome { Whiff, Hit, Dodged, Banana, Dummy }

    /// <summary>
    /// Controlador del jugador en red (Netcode for GameObjects, Client-Server).
    ///
    /// Quién hace qué:
    ///  - DUEÑO (el cliente que controla este mapache): lee input, mueve el Rigidbody,
    ///    gasta estamina y escribe el estado. NetworkTransform (modo Owner) + NetworkRigidbody
    ///    (Use Rigid Body For Motion) replican la posición.
    ///  - SERVIDOR: valida y ejecuta lo que afecta a la partida (inventario, golpes, interacciones).
    ///  - RESTO DE CLIENTES: solo leen el estado replicado para animar y mostrar la barra.
    ///    Allí NetworkRigidbody pone el Rigidbody en kinematic y lo mueve con lo que llega por red.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Rigidbody), typeof(PlayerInputHandler), typeof(PlayerInventory))]
    public class PlayerController : NetworkBehaviour
    {
        [Header("Movimiento")]
        [SerializeField] float walkSpeed = 3.5f;
        [SerializeField] float runSpeed = 6.5f;
        [Tooltip("Aceleración al arrancar o ganar velocidad (m/s²). Más baja = arranque con más inercia.")]
        [SerializeField] float groundAcceleration = 16f;
        [Tooltip("Frenada al soltar el stick o ir más despacio (m/s²). Algo mayor que la aceleración: frena antes de lo que arranca.")]
        [SerializeField] float groundDeceleration = 24f;
        [Tooltip("Frenada al cambiar de sentido de golpe (derrape): primero frena y luego arranca hacia el otro lado.")]
        [SerializeField] float reverseDeceleration = 40f;
        [Tooltip("Por debajo de este coseno entre la velocidad y el input se considera cambio de sentido (-0.5 = más de 120°).")]
        [SerializeField, Range(-1f, 0f)] float reverseThreshold = -0.5f;
        [Tooltip("Lo que gira la velocidad (grados/s) andando y corriendo: corriendo traza curvas más abiertas.")]
        [SerializeField] Vector2 velocityTurnRate = new(900f, 380f);
        [Tooltip("Lo que gira el cuerpo (grados/s) andando y corriendo.")]
        [SerializeField] Vector2 bodyTurnRate = new(900f, 540f);
        [Tooltip("Multiplicador de la aceleración y del giro con la bolsa llena (pesa: arranca y gira peor).")]
        [SerializeField, Range(0.1f, 1f)] float fullBagAccelerationMultiplier = 0.7f;
        [Tooltip("Gravedad extra sobre la del Rigidbody para que caiga con peso (0 = solo la de Unity).")]
        [SerializeField] float extraGravity = 10f;
        [SerializeField, Range(0f, 1f)] float moveDeadzone = 0.15f;
        [Tooltip("Multiplicador de velocidad mientras se hace una acción (golpear, usar...).")]
        [SerializeField, Range(0f, 1f)] float actionMoveMultiplier = 0.3f;

        [Header("Estamina")]
        [SerializeField] float maxStamina = 100f;
        [SerializeField] float staminaDrainPerSecond = 12f;
        [SerializeField] float staminaRegenPerSecond = 30f;
        [Tooltip("Segundos sin correr antes de empezar a regenerar.")]
        [SerializeField] float staminaRegenDelay = 0.3f;
        [Tooltip("Si llegas a 0, no puedes volver a correr hasta recuperar este porcentaje.")]
        [SerializeField, Range(0f, 1f)] float exhaustedRecoverThreshold = 0.3f;

        [Header("Peso del loot")]
        [Tooltip("Multiplicador de velocidad cuando la bolsa ha alcanzado Bag Full Weight.")]
        [SerializeField, Range(0.1f, 1f)] float fullBagSpeedMultiplier = 0.75f;
        [Tooltip("Multiplicador de la velocidad (y por tanto la distancia) del dash con la bolsa llena.")]
        [SerializeField, Range(0.1f, 1f)] float fullBagDashMultiplier = 0.75f;
        [Tooltip("Multiplicador de TODO el gasto de estamina (correr, dash, puñetazo) con la bolsa llena.")]
        [SerializeField, Min(1f)] float fullBagStaminaCostMultiplier = 1.5f;

        [Header("Duración de acciones (s)")]
        [SerializeField] float interactDuration = 0.4f;
        [SerializeField] float switchItemDuration = 0.25f;
        [SerializeField] float punchDuration = 0.45f;
        [SerializeField] float useItemDuration = 0.5f;

        [Header("Interacción (solo por delante y a la altura del golpe: usa Punch Height)")]
        [Tooltip("Distancia hacia delante del centro de la esfera de interacción.")]
        [SerializeField] float frontInteractRange = 0.8f;
        [SerializeField] float frontInteractRadius = 0.55f;
        [SerializeField] LayerMask interactMask = ~0;
        [Tooltip("Tiempo mínimo entre cada objeto recogido al mantener Interact.")]
        [SerializeField] float interactRepeatInterval = 0.25f;
        [Tooltip("Con la bebida energética: multiplicador del tiempo de saquear y de vender (0,5 = el doble de rápido).")]
        [SerializeField, Range(0.1f, 1f)] float energyActionTimeScale = 0.5f;
        float interactRepeatTimer;

        [Header("Golpe")]
        [Tooltip("Usar este collider para recibir el golpe en lugar del de este mismo GameObject")]
        [SerializeField] Collider hitCollider;
        [Tooltip("Momento del golpe en el que se comprueba el impacto (frame activo).")]
        [SerializeField] float punchHitDelay = 0.15f;
        [SerializeField] float punchRange = 0.9f;
        [SerializeField] float punchHeight = 1f;
        [SerializeField] float punchRadius = 0.6f;
        [Tooltip("Fuerza base del empujón. Cada tipo de golpe recibido la multiplica (ver Recibir golpe).")]
        [SerializeField] float punchKnockback = 8f;
        [SerializeField] float knockbackDamping = 6f;

        [Header("Espuma del extintor")]
        [Tooltip("Segundos que sigue pringado (frenado, cada vez menos) al salir de la espuma.")]
        [SerializeField, Min(0f)] float foamStickTime = 0.6f;
        [Tooltip("Velocidad al andar mientras rocía: hacia el chorro (x) y alejándose de él (y).")]
        [SerializeField] Vector2 sprayMoveMultiplier = new(0.55f, 0.9f);
        [Tooltip("Empujón hacia atrás al abrir el chorro (m/s).")]
        [SerializeField, Min(0f)] float sprayKick = 1.6f;
        [Tooltip("Empuje continuo hacia atrás mientras sale el chorro (m/s², se queda en ~1/6 de esto en m/s).")]
        [SerializeField, Min(0f)] float sprayPush = 3f;
        [Tooltip("Espera tras terminar un puñetazo antes de poder dar otro (anti-spam). " +
                 "Junto con el stun ligero deja un pequeño hueco para que la víctima escape con un dash.")]
        [SerializeField] float punchCooldown = 0.2f;
        [Tooltip("Margen extra que acepta el servidor al validar la distancia del golpe (latencia).")]
        [SerializeField] float hitValidationTolerance = 1.5f;
        [SerializeField] LayerMask hitMask = ~0;
        [Tooltip("Estamina que gasta cada puñetazo (fracción de la máxima). Sin bastante estamina no se puede golpear.")]
        [SerializeField, Range(0f, 1f)] float punchStaminaCost = 0f;

        [Tooltip("Multiplicador de velocidad durante el puñetazo: va por el tren superior, así que se puede golpear andando o corriendo.")]
        [SerializeField, Range(0f, 1f)] float punchMoveMultiplier = 0.9f;

        [Header("Golpe cargado (mantener Usar con las manos vacías)")]
        [Tooltip("Hasta aquí es un toque: puñetazo normal, sin frenar ni dejar de correr. A partir de aquí empieza a cargar.")]
        [SerializeField] float chargeThreshold = 0.2f;
        [Tooltip("Segundos manteniendo (contando el umbral) para que el puñetazo salga cargado. Si se suelta antes, es normal.")]
        [SerializeField] float punchChargeTime = 3f;
        [Tooltip("Multiplicador extra del knockback del golpe cargado (encima del del golpe fuerte; 1 = como el 3º del combo).")]
        [SerializeField] float chargedKnockbackMultiplier = 1f;
        [Tooltip("Estamina extra (fracción de la máxima) del golpe cargado, sumada a Punch Stamina Cost.")]
        [SerializeField, Range(0f, 1f)] float chargedPunchExtraStaminaCost = 0f;
        [Tooltip("Primer nivel de carga: segundos manteniendo (contando el umbral) para un golpe más fuerte que el normal " +
                 "sin llegar al cargado. 0 = sin nivel intermedio.")]
        [SerializeField, Min(0f)] float chargeTimeLevel1 = 1f;
        [Tooltip("Multiplicador del knockback del golpe de nivel 1.")]
        [SerializeField, Min(1f)] float level1KnockbackMultiplier = 1.4f;
        [Tooltip("Golpes del combo que cuenta el de nivel 1 (2 = vale por dos para el derribo).")]
        [SerializeField, Range(1, 3)] int level1ComboHits = 2;

        [Header("Usar objeto (botón propio: clic derecho / RB)")]
        [Tooltip("Segundos manteniendo el botón de objeto para pasar a apuntar a mano. Un toque más corto lanza con autoapuntado.")]
        [SerializeField, Min(0f)] float manualAimDelay = 0.18f;
        [Tooltip("A qué distancia delante del jugador aparece el punto de caída al empezar a apuntar con el stick.")]
        [SerializeField, Min(0f)] float aimTargetStartDistance = 4f;
        [Tooltip("Lo más cerca que puede quedar el punto de caída al apuntar a mano (metros).")]
        [SerializeField, Min(0f)] float aimTargetMinDistance = 1.3f;
        [Tooltip("Mando: metros por segundo a los que el stick derecho mueve el punto de caída (bajo = más control).")]
        [SerializeField, Min(0.1f)] float aimStickSpeed = 4f;

        [Header("Asistencia al apuntar con mando")]
        [Tooltip("Mando: al empezar a apuntar, si hay un rival al alcance delante (dentro de este ángulo a cada lado), el punto sale ya encima de él. 0 = desactivado.")]
        [SerializeField, Range(0f, 180f)] float aimAssistStartAngle = 70f;
        [Tooltip("Mando: a menos de estos metros de un rival, el punto de caída se va hacia él (imán).")]
        [SerializeField, Min(0f)] float aimAssistRadius = 2.2f;
        [Tooltip("Mando: a menos de estos metros, el punto queda clavado en el rival (imán al máximo).")]
        [SerializeField, Min(0f)] float aimAssistSnapRadius = 0.8f;
        [Tooltip("Mando: cuánto tira el imán (0 = nada, 1 = lo pone justo encima).")]
        [SerializeField, Range(0f, 1f)] float aimAssistStrength = 0.9f;
        [Tooltip("Mando: velocidad del stick encima de un rival (fracción de Aim Stick Speed): frena para no pasarse.")]
        [SerializeField, Range(0.05f, 1f)] float aimAssistFriction = 0.45f;
        [Tooltip("Mando: con un rival enganchado, el punto le sigue cuando se mueve.")]
        [SerializeField] bool aimAssistFollow = true;
        [Tooltip("Mando: segundos que tarda el punto en ir hacia donde lo lleva el imán (suaviza los saltos).")]
        [SerializeField, Min(0f)] float aimAssistSmoothing = 0.06f;

        [Header("Autoapuntado de golpe y de recoger")]
        [Tooltip("Al soltar el golpe, gira hacia el rival más cercano dentro de este alcance (m). 0 = desactivado.")]
        [SerializeField, Min(0f)] float punchAssistRange = 2.2f;
        [Tooltip("Grados a cada lado de hacia donde mira (o hacia donde empuja el stick) en los que engancha al rival.")]
        [SerializeField, Range(0f, 180f)] float punchAssistAngle = 110f;
        [Tooltip("Al interactuar, gira hacia la estantería o punto de venta más cercano dentro de este alcance (m). 0 = desactivado.")]
        [SerializeField, Min(0f)] float interactAssistRange = 1.8f;
        [SerializeField, Range(0f, 180f)] float interactAssistAngle = 80f;
        [Tooltip("Segundos que se queda mirando al rival tras engancharlo al golpear (el stick no le gira mientras).")]
        [SerializeField, Min(0f)] float assistHoldTime = 0.25f;
        [Tooltip("Al lootear: 0 = mira al punto más cercano de la estantería, 1 = a su centro. Más alto = se gira más hacia ella.")]
        [SerializeField, Range(0f, 1f)] float interactAssistCenterBias = 0.6f;

        [Header("Rebote al chocar corriendo")]
        [Tooltip("Velocidad contra la pared (m/s) a partir de la que rebota. Andando no llega.")]
        [SerializeField, Min(0f)] float bounceMinImpact = 5f;
        [Tooltip("Parte de la velocidad del choque que se devuelve como rebote (0 = nada, 1 = rebote completo).")]
        [SerializeField, Range(0f, 1f)] float bounceStrength = 0.35f;
        [Tooltip("Cuánto conserva del avance al chocar (0 = se para en seco).")]
        [SerializeField, Range(0f, 1f)] float bounceKeepSpeed = 0.25f;
        [Tooltip("Segundos mínimos entre dos rebotes (para no encadenarlos contra la misma pared).")]
        [SerializeField, Min(0f)] float bounceCooldown = 0.35f;

        /// <summary>Cómo reacciona el jugador a un tipo de golpe.</summary>
        [Serializable]
        public struct HitReaction
        {
            [Tooltip("Multiplica el knockback que llega (punchKnockback en el puñetazo).")]
            public float knockbackMultiplier;
            [Tooltip("Velocidad vertical al recibirlo (pequeño salto). 0 = ninguno.")]
            public float upwardVelocity;
            [Tooltip("Segundos sin control.")]
            public float stunDuration;
            [Tooltip("No le pueden golpear mientras está aturdido (evita rematar en el suelo).")]
            public bool invulnerableWhileStunned;
            [Tooltip("I-frames al recuperar el control (se cancelan si ataca o hace dash).")]
            public float recoveryInvulnerability;

            /// <summary>Lo que dura el parpadeo: stun + i-frames de recuperación.</summary>
            public float BlinkDuration => stunDuration + recoveryInvulnerability;
        }

        [Header("Recibir golpe (combo)")]
        [Tooltip("Golpe nº X del combo que derriba (golpe fuerte). Los anteriores son ligeros.")]
        [SerializeField, Min(1)] int hitsForHeavy = 3;
        [Tooltip("Si pasa este tiempo sin recibir golpes, el combo vuelve a 0.")]
        [SerializeField] float comboResetTime = 1.5f;
        [Tooltip("Golpes 1º y 2º: stun corto, se puede encadenar (pero hay hueco para escapar con dash).")]
        [SerializeField]
        HitReaction lightHit = new()
        {
            knockbackMultiplier = 0.6f,
            upwardVelocity = 0f,
            stunDuration = 0.45f,
            invulnerableWhileStunned = false,
            recoveryInvulnerability = 0f,
        };
        [Tooltip("Golpe 3º: derriba, invulnerable en el suelo y al levantarse. Reinicia el combo.")]
        [SerializeField]
        HitReaction heavyHit = new()
        {
            knockbackMultiplier = 1.8f,
            upwardVelocity = 4f,
            stunDuration = 1f,
            invulnerableWhileStunned = true,
            recoveryInvulnerability = 0.8f,
        };

        [Header("Dash")]
        [SerializeField] float dashSpeed = 14f;
        [SerializeField] float dashDuration = 0.25f;
        [Tooltip("Multiplicador de dashSpeed a lo largo del dash (X: 0-1 tiempo normalizado).")]
        [SerializeField] AnimationCurve dashSpeedCurve = AnimationCurve.EaseInOut(0f, 1f, 1f, 0.4f);
        [Tooltip("Segundos de espera tras terminar un dash antes de poder hacer otro.")]
        [SerializeField] float dashCooldown = 1f;
        [Tooltip("Estamina que gasta cada dash (fracción de la máxima). Sin bastante estamina no se puede hacer.")]
        [SerializeField, Range(0f, 1f)] float dashStaminaCostFraction = 0.15f;
        [Tooltip("Inicio de los invincibility-frames, en segundos desde que empieza el dash.")]
        [SerializeField] float invincibilityStart = 0f;
        [Tooltip("Duración de los invincibility-frames (0 = sin invencibilidad).")]
        [SerializeField] float invincibilityDuration = 0.2f;

        [Header("Debug")]
        [Tooltip("Gizmos en Play: rango del puñetazo, i-frames del dash e interacción mientras ocurren.")]
        [SerializeField] bool drawRuntimeGizmos = true;
        [Tooltip("Segundos que se queda dibujada la comprobación del golpe (frame activo).")]
        [SerializeField] float punchGizmoTime = 0.25f;

        [Header("Cámara (Target Group)")]
        [SerializeField] float cameraWeight = 1f;
        [SerializeField] float cameraRadius = 1.5f;

        [Header("Recuperación tras objetos (machacar Dash)")]
        [Tooltip("Pulsaciones de Dash seguidas para levantarse. Cuentan también durante el aturdimiento, " +
                 "así quien machaca rápido se levanta en cuanto acaba.")]
        [SerializeField, Min(1)] int itemRecoveryPresses = 6;
        [Tooltip("Lo que baja el progreso por segundo sin pulsar (fracción de 0 a 1).")]
        [SerializeField, Min(0f)] float itemRecoveryDecayPerSecond = 0.5f;

        [Tooltip("Velocidad vertical al terminar de recuperarse.")]
        [SerializeField] float itemRecoveryJumpVelocity = 3f;
        [Tooltip("Tras levantarse, Dash no hace dash hasta pasar estos segundos sin pulsarlo: si sigue machacando, no sale ninguno.")]
        [SerializeField, Min(0f)] float recoveryDashLock = 0.4f;
        [Tooltip("Segundos tras levantarse en los que otro objeto (plátano, palomitas) no le vuelve a tumbar. " +
                 "Mientras está tirado tampoco. Evita quedarse encadenado en una alfombra de plátanos.")]
        [SerializeField, Min(0f)] float itemRecoveryStunImmunity = 1.5f;
        [Tooltip("I-frames contra golpes al levantarse del plátano (como los del derribo; se gastan al atacar o hacer dash).")]
        [SerializeField, Min(0f)] float itemRecoveryInvulnerability = 0.5f;

        [Header("Respuesta del control")]
        [Tooltip("Segundos que se guarda una pulsación (golpe, dash, interactuar, objeto) que llega mientras otra " +
                 "acción o un cooldown la impiden: sale en cuanto se pueda. 0 = sin buffer.")]
        [SerializeField, Min(0f)] float inputBufferTime = 0.15f;
        [Tooltip("Se puede cancelar el final del puñetazo (tras su frame activo) con un dash.")]
        [SerializeField] bool dashCancelsPunchRecovery = true;
        [Tooltip("Con la bolsa llena se puede hacer dash (más corto, según Full Bag Dash Multiplier). Si no, el botón " +
                 "solo vibra.")]
        [SerializeField] bool allowDashWithFullBag = true;
        [Tooltip("Volumen de los golpes y dashes de los rivales (suenan en 3D, desde donde están).")]
        [SerializeField, Range(0f, 1f)] float remoteActionVolume = 0.7f;
        [Tooltip("SFX (solo el dueño) cuando una acción no sale por falta de estamina. Vacío = solo vibración y aviso.")]
        [SerializeField] Racoon.Feedback.SfxCue refusedSfx = new();
        [Tooltip("SFX (solo el dueño) al completar la carga del golpe: «ya está listo».")]
        [SerializeField] Racoon.Feedback.SfxCue chargeReadySfx = new();
        [Tooltip("SFX (solo el dueño) al llegar al primer nivel de carga del golpe.")]
        [SerializeField] Racoon.Feedback.SfxCue chargeLevel1Sfx = new();

        [Header("Esquiva perfecta")]
        [Tooltip("Estamina (fracción de la máxima) que se recupera al esquivar un puñetazo con el dash.")]
        [SerializeField, Range(0f, 1f)] float perfectDodgeStaminaRefund = 0.2f;
        [Tooltip("SFX (solo el dueño) de la esquiva perfecta: «fiuu» rápido.")]
        [SerializeField] Racoon.Feedback.SfxCue perfectDodgeSfx = new();

        [Header("Resbalón (plátano)")]
        [Tooltip("Parte de la velocidad que llevaba que conserva al resbalar (1 = toda, >1 sale disparado).")]
        [SerializeField, Min(0f)] float slipMomentumMultiplier = 1.2f;
        [Tooltip("Velocidad mínima del resbalón aunque fuera despacio (en la dirección en la que iba o miraba).")]
        [SerializeField, Min(0f)] float slipMinSpeed = 3f;
        [Tooltip("Frenado mientras patina (más bajo = patina más lejos). Los golpes normales usan Knockback Damping.")]
        [SerializeField, Min(0.1f)] float slipDamping = 2.5f;
        [Tooltip("Segundos que patina y gira.")]
        [SerializeField, Min(0f)] float slipDuration = 0.6f;
        [Tooltip("Vueltas sobre sí mismo mientras patina (0 = no gira).")]
        [SerializeField, Min(0f)] float slipSpinTurns = 1f;

        [Header("Eventos (se lanzan en TODOS los clientes)")]
        public UnityEvent<PlayerController> onInteract;
        public UnityEvent<ItemData> onItemUsed;
        /// <summary>
        /// Cualquier golpe que ENTRA (no en i-frames), ligero o fuerte. Parámetro: quien golpea (puede ser null).
        /// </summary>
        public UnityEvent<PlayerController> onHitReceived;
        /// <summary>
        /// Golpes ligeros del combo (1º y 2º). Parámetros: quien golpea (puede ser null) y nº de golpe (1, 2...).
        /// PlayerVFX se suscribe solo por código (parpadeo).
        /// </summary>
        public UnityEvent<PlayerController, int> onLightHit;
        /// <summary>
        /// Golpe fuerte (3º del combo): derribo. Parámetro: quien golpea (puede ser null).
        /// PlayerVFX se suscribe solo por código (parpadeo largo).
        /// </summary>
        public UnityEvent<PlayerController> onHeavyHit;
        /// <summary>
        /// Al empezar un dash. Parámetro: dirección del dash (horizontal, normalizada), la misma en todos
        /// los clientes. PlayerVFX se suscribe solo por código; aquí puedes añadir sonido, cámara...
        /// </summary>
        public UnityEvent<Vector3> onDash;

        /// <summary>Estado + contador de acciones en una sola variable, para que lleguen juntos.</summary>
        public struct NetState : INetworkSerializeByMemcpy, IEquatable<NetState>
        {
            public PlayerState State;
            // Se incrementa en cada acción: así se detectan two golpes seguidos aunque el
            // estado no pase visiblemente por Idle entre ellos.
            public byte ActionSequence;
            // I-frames (dash, derribo, recuperación): el servidor lo consulta para descartar golpes.
            public bool Invulnerable;
            // Mantiene Usar cargando un puñetazo (para animación / VFX de carga en todos los clientes).
            public bool ChargingPunch;
            // El último puñetazo (State == Punch) es cargado: SwingVFX lo pinta naranja.
            public bool ChargedPunch;
            // Tirado por un objeto o recién levantado: los objetos que tumban (plátano, palomitas) no le afectan.
            // Separado de Invulnerable para que el dash NO esquive los plátanos (eso sigue como estaba).
            public bool StunImmune;

            public bool Equals(NetState other) =>
                State == other.State && ActionSequence == other.ActionSequence && Invulnerable == other.Invulnerable &&
                ChargingPunch == other.ChargingPunch && ChargedPunch == other.ChargedPunch &&
                StunImmune == other.StunImmune;
        }

        // El dueño escribe, todos leen.
        readonly NetworkVariable<NetState> netState = new(
            new NetState { State = PlayerState.Idle },
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

        readonly NetworkVariable<bool> energyDrinkVisible = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        // Hora de servidor a la que acaba: así todos los equipos parpadean a la vez al final de la bebida.
        readonly NetworkVariable<double> energyDrinkEndTime = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        readonly NetworkVariable<float> staminaNormalized = new(
            1f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

        /// <summary>
        /// El jugador controlado en esta máquina (null hasta que spawnea). En las partidas locales, la primera persona
        /// (P1); los demás jugadores de esta máquina están en <see cref="LocalPlayers"/>.
        /// </summary>
        public static PlayerController Local { get; private set; }

        static readonly System.Collections.Generic.List<PlayerController> localPlayers = new();
        /// <summary>Todos los jugadores que mueve esta máquina (personas e IA). En online, solo el propio.</summary>
        public static System.Collections.Generic.IReadOnlyList<PlayerController> LocalPlayers => localPlayers;

        static readonly System.Collections.Generic.List<PlayerController> allPlayers = new();
        /// <summary>Todos los jugadores spawneados (de esta máquina y de las demás). Evita FindObjectsByType cada frame.</summary>
        public static System.Collections.Generic.IReadOnlyList<PlayerController> All => allPlayers;

        // Collider de golpe (hitCollider) → jugador, para no recorrer todos los NetworkObjects en cada puñetazo.
        static readonly System.Collections.Generic.Dictionary<Collider, PlayerController> hitColliderOwners = new();

        // Control de los jugadores de esta máquina: lo que pide la partida (cuenta atrás, final...) y la pausa, por separado.
        // Así, al despausar vuelve justo lo que tocaba (antes despausar en la cuenta atrás o en el final devolvía el control).
        static bool localInputWanted = true;
        static bool localInputPaused;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetLocalStatics()
        {
            Local = null;
            localPlayers.Clear();
            allPlayers.Clear();
            hitColliderOwners.Clear();
            localInputWanted = true;
            localInputPaused = false;
        }

        /// <summary>Congela o devuelve el control a todos los jugadores de esta máquina (cuenta atrás, final).</summary>
        public static void SetLocalInputEnabled(bool enabled)
        {
            localInputWanted = enabled;
            ApplyLocalInput();
        }

        /// <summary>Pausa: quita el control sin olvidar si la partida lo daba. Al quitar la pausa vuelve lo que tocaba.</summary>
        public static void SetLocalInputPaused(bool paused)
        {
            localInputPaused = paused;
            ApplyLocalInput();
        }

        public static bool LocalInputPaused => localInputPaused;

        static void ApplyLocalInput()
        {
            bool enabled = localInputWanted && !localInputPaused;
            foreach (PlayerController player in localPlayers)
                if (player != null && player.input != null) player.input.SetInputEnabled(enabled);
        }

        /// <summary>Está escondido dentro de una ventilación (replicado: vale en todas las máquinas).</summary>
        public bool IsHiddenInVent => ventilation != null && ventilation.IsInsideVentSynced;

        /// <summary>
        /// Se puede apuntar / dirigir algo contra este jugador: está en la partida, no es invisible (Antifas) y no está
        /// escondido en una ventilación.
        /// </summary>
        public bool IsTargetable => IsSpawned && !IsHiddenInVent && !AntifasCloak.IsCloaked(this);

        // ---- Partidas locales (un solo equipo con varios jugadores) ----

        int localSlot = -1;
        bool isAI;

        /// <summary>
        /// Partida local: hueco del jugador (0 = P1) y si lo lleva la IA; si es una persona, su dispositivo
        /// (null = cambia al último dispositivo usado, como en online). Solo servidor, ANTES de Spawn.
        /// </summary>
        public void ConfigureLocal(int slot, bool ai, UnityEngine.InputSystem.InputDevice device)
        {
            localSlot = slot;
            isAI = ai;
            if (input == null) input = GetComponent<PlayerInputHandler>();
            if (ai) input.ConfigureAI();
            else if (device != null) input.ConfigureFixedDevice(device);
            if (ai && !TryGetComponent(out PlayerAIBrain _)) gameObject.AddComponent<PlayerAIBrain>();
        }

        /// <summary>
        /// La persona de esta máquina más cercana a <paramref name="position"/> (multijugador local: los avisos del
        /// mundo, como «mantén para vender», son para quien está al lado). Null si no hay ninguna.
        /// </summary>
        public static PlayerController NearestLocalHuman(Vector3 position)
        {
            PlayerController best = null;
            float bestDistance = float.MaxValue;
            foreach (PlayerController player in localPlayers)
            {
                if (player == null || !player.IsLocalHuman) continue;
                float distance = (player.transform.position - position).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = player;
                }
            }
            return best;
        }

        /// <summary>Hay más de una persona jugando en esta máquina.</summary>
        public static bool HasSeveralLocalHumans
        {
            get
            {
                int count = 0;
                foreach (PlayerController player in localPlayers)
                    if (player != null && player.IsLocalHuman && ++count > 1) return true;
                return false;
            }
        }

        /// <summary>Lo lleva la IA.</summary>
        public bool IsAI => isAI;
        /// <summary>Hueco en la partida local (0 = P1). -1 en online.</summary>
        public int LocalSlot => localSlot;

        /// <summary>
        /// Identidad del jugador en la partida: en online su OwnerClientId; en local (todos son del host) su hueco.
        /// Úsalo en lugar de OwnerClientId para saber «quién» es (neveras, ganador...).
        /// </summary>
        public ulong PlayerKey => localSlot >= 0 ? (ulong)localSlot : OwnerClientId;

        /// <summary>Lo controla una persona sentada en esta máquina (no la IA ni otro equipo).</summary>
        public bool IsLocalHuman => IsSpawned && IsOwner && !isAI;

        /// <summary>
        /// Los efectos de cámara/pantalla PERSONALES de este jugador (golpes, correr, tomatazo, llamas...) se ven en
        /// esta pantalla: es una persona de esta máquina y no comparte pantalla con otras. En el multijugador local
        /// en una pantalla nunca: ahí solo se ven los efectos que afectan a todos (tiempo, eventos, final).
        /// </summary>
        public bool OwnsScreenEffects => IsLocalHuman && !Racoon.Network.GameSession.SharedScreen;

        /// <summary>
        /// Lo contrario de GetCameraRelativeDirection: el stick que mueve hacia <paramref name="worldDirection"/>
        /// con la cámara actual (lo usa la IA).
        /// </summary>
        public Vector2 MoveInputFor(Vector3 worldDirection)
        {
            worldDirection.y = 0f;
            if (worldDirection.sqrMagnitude < 0.0001f) return Vector2.zero;
            worldDirection.Normalize();
            if (cameraTransform == null && Camera.main != null) cameraTransform = Camera.main.transform;
            if (cameraTransform == null) return new Vector2(worldDirection.x, worldDirection.z);
            Vector3 forward = Vector3.ProjectOnPlane(cameraTransform.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.ProjectOnPlane(cameraTransform.up, Vector3.up);
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector2 move = new(Vector3.Dot(worldDirection, right), Vector3.Dot(worldDirection, forward));
            // Con el hongo los controles van al revés: la IA también lo compensa.
            return invertedTimer > 0f ? -move : move;
        }
        public static event Action<PlayerController> LocalPlayerSpawned;
        /// <summary>Aparece cualquier jugador (local o no), en todas las máquinas.</summary>
        public static event Action<PlayerController> AnySpawned;

        /// <summary>(anterior, nuevo). Todos los clientes.</summary>
        public event Action<PlayerState, PlayerState> StateChanged;
        /// <summary>Se lanza al empezar una acción (Interact, SwitchItem, Punch, UseItem). Todos los clientes.</summary>
        public event Action<PlayerState> ActionStarted;
        /// <summary>Choque contra una pared corriendo (rebote). Solo en el cliente dueño.</summary>
        public event Action Bumped;
        /// <summary>Solo dueño. Ha intentado correr/dash/golpear sin estamina suficiente (la barra puede avisar).</summary>
        public event Action StaminaRefused;
        /// <summary>
        /// Solo dueño, al instante: su puñetazo ha encontrado a un rival (antes de que el servidor lo confirme). Para el
        /// hit confirm sin esperar a la red. Parámetro: la víctima.
        /// </summary>
        public event Action<PlayerController> PunchConnected;
        /// <summary>Solo dueño. La carga del golpe ha llegado al máximo (al soltar saldrá cargado).</summary>
        public event Action PunchChargeReady;
        /// <summary>Solo dueño, en el frame activo del puñetazo: qué ha pasado (al aire, golpe, esquivado...).</summary>
        public event Action<PunchOutcome> PunchResolved;
        /// <summary>Solo dueño. Ha esquivado el puñetazo de un rival (estaba en i-frames del dash).</summary>
        public event Action DodgedPunch;
        /// <summary>Solo dueño. Un objeto le ha tumbado (true = resbalón de plátano).</summary>
        public event Action<bool> ItemStunned;

        public PlayerState State => netState.Value.State;
        /// <summary>Está en invincibility-frames. Replicado: válido en todos los clientes y en el servidor.</summary>
        public bool IsInvulnerable => netState.Value.Invulnerable;
        /// <summary>
        /// Tirado por un objeto o recién levantado: no le tumba otro objeto (plátano, palomitas). Replicado: válido en
        /// el servidor, que lo mira antes de gastar el plátano o soltarle loot.
        /// </summary>
        public bool IsStunImmune => netState.Value.StunImmune;
        public float DashDuration => dashDuration;

        // ---- Levantarse machacando Dash (para el indicador del HUD; solo tiene sentido en el dueño) ----

        /// <summary>Tirado por un objeto: tiene que machacar Dash para levantarse (también durante el aturdimiento).</summary>
        public bool IsItemRecoveryRequired => itemRecoveryRequired;
        /// <summary>Ya ha acabado el aturdimiento obligatorio: se levanta en cuanto llene el progreso.</summary>
        public bool IsItemRecoveryActive => itemRecoveryRequired && actionTimer <= 0f;
        /// <summary>Progreso de 0 a 1 (sube con cada pulsación, baja solo si deja de pulsar).</summary>
        public float ItemRecoveryNormalized => itemRecoveryProgress;
        public int ItemRecoveryPresses => itemRecoveryPresses;
        /// <summary>Solo dueño. Al quedar tirado por un objeto (empieza a poder machacar).</summary>
        public event Action ItemRecoveryStarted;
        /// <summary>Solo dueño. Cada pulsación que cuenta. Parámetro: progreso (0-1) tras la pulsación.</summary>
        public event Action<float> ItemRecoveryMashed;
        /// <summary>Solo dueño. Al levantarse.</summary>
        public event Action ItemRecoveryFinished;

        // ---- Golpe cargado ----

        /// <summary>Está cargando un puñetazo. Replicado: válido en todos los clientes.</summary>
        public bool IsChargingPunch => netState.Value.ChargingPunch;
        /// <summary>El puñetazo en curso es cargado. Replicado: válido en todos los clientes.</summary>
        public bool IsChargedPunch => netState.Value.ChargedPunch;
        /// <summary>Carga de 0 a 1 (1 = el puñetazo saldría cargado). Solo tiene sentido en el dueño.</summary>
        public float PunchChargeNormalized => chargingPunch && punchChargeTime > 0f ? Mathf.Clamp01(punchChargeTimer / punchChargeTime) : 0f;
        /// <summary>Segundos manteniendo hasta que el puñetazo sale cargado (los VFX de los demás clientes cuentan con esto).</summary>
        public float PunchChargeTime => punchChargeTime;
        /// <summary>Hasta aquí es un toque (puñetazo normal); el VFX de carga espera a que pase.</summary>
        public float PunchChargeThreshold => chargeThreshold;
        /// <summary>Todos los clientes. Empieza (true) o acaba (false) de cargar un puñetazo.</summary>
        public event Action<bool> ChargingPunchChanged;
        /// <summary>El último golpe recibido fue un puñetazo cargado (para el impacto naranja). Todos los clientes.</summary>
        public bool LastHitWasCharged { get; private set; }
        public HitReaction LightHit => lightHit;
        public HitReaction HeavyHit => heavyHit;
        public int HitsForHeavy => hitsForHeavy;
        public float StaminaNormalized => staminaNormalized.Value;
        /// <summary>Bebida energética activa, válido en todos los equipos (el HUD también la enseña en el rival).</summary>
        public bool EnergyDrinkVisible => energyDrinkVisible.Value;
        /// <summary>Segundos que le quedan a la bebida energética, válido en todos los equipos.</summary>
        public float EnergyDrinkRemaining => energyDrinkVisible.Value
            ? Mathf.Max(0f, (float)(energyDrinkEndTime.Value - Racoon.GameClock.Now))
            : 0f;
        /// <summary>Solo tiene sentido en el dueño.</summary>
        public bool IsExhausted => exhausted;
        /// <summary>Bebida energética activa (estamina infinita, dash sin cooldown). Solo tiene sentido en el dueño.</summary>
        public bool IsEnergized => infiniteDashActive;
        /// <summary>Segundos que le quedan a la bebida energética. Solo tiene sentido en el dueño.</summary>
        public float EnergyRemaining => infiniteDashTimer;
        /// <summary>Lo que dura la bebida energética que se ha tomado. Solo tiene sentido en el dueño.</summary>
        public float EnergyDuration => infiniteDashDuration;
        /// <summary>
        /// Bebida energética activa, válido en el dueño y en el servidor (que lleva su propia cuenta para no dejar
        /// tomarse otra a la vez). En los demás clientes, false.
        /// </summary>
        public bool IsEnergyDrinkActive => IsOwner ? infiniteDashActive : IsServer && Time.time < serverEnergyEndTime;
        /// <summary>Solo dueño. Ha intentado usar un objeto que ahora no se puede (p. ej. otra bebida con la primera activa).</summary>
        public event Action<ItemData> ItemUseRefused;

        // Despertador-mina pegado encima (AlarmMine): hasta cuándo, en reloj del servidor, y lo que se le frena.
        // Lo escribe el servidor; el aspecto, el temblor y la vibración los pone PlayerAlarmStuck en cada máquina.
        readonly NetworkVariable<double> alarmEndTime = new(0);
        readonly NetworkVariable<float> alarmDuration = new(1f);
        readonly NetworkVariable<float> alarmSpeedMultiplier = new(1f);

        /// <summary>Segundos que le quedan con el despertador pegado. Todas las máquinas.</summary>
        public float AlarmRemaining => IsSpawned ? Mathf.Max(0f, (float)(alarmEndTime.Value - Racoon.GameClock.Now)) : 0f;
        public bool IsAlarmStuck => AlarmRemaining > 0f;
        /// <summary>Lo que dura el despertador que lleva pegado (para barras y fundidos). Todas las máquinas.</summary>
        public float AlarmDuration => alarmDuration.Value;

        /// <summary>Solo servidor. Le pega un despertador sonando durante <paramref name="duration"/> segundos.</summary>
        public void ServerStickAlarm(float duration, float speedMultiplier)
        {
            if (!IsServer || duration <= 0f) return;
            alarmDuration.Value = duration;
            alarmSpeedMultiplier.Value = Mathf.Clamp01(speedMultiplier);
            alarmEndTime.Value = Racoon.GameClock.Now + duration;
        }

        // Extintor (FoamExtinguisherEffect): espuma gastada del depósito, 0 = lleno, 1 = vacío. La escribe el servidor
        // al disparar y vuelve a 0 cuando el extintor se gasta o deja de estar en el inventario.
        readonly NetworkVariable<float> foamSpent = new(0f);

        /// <summary>Espuma que le queda al extintor (1 = lleno). Todas las máquinas.</summary>
        public float FoamRemaining => Mathf.Clamp01(1f - foamSpent.Value);

        /// <summary>Solo servidor.</summary>
        public void ServerSetFoamSpent(float spent)
        {
            if (IsServer) foamSpent.Value = Mathf.Clamp01(spent);
        }

        // Chorro del extintor: dónde cae (xyz) y si está saliendo (w). Lo escribe el dueño; lo pinta PlayerFoamFX.
        readonly NetworkVariable<Vector4> netSpray = new(
            Vector4.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        /// <summary>Está saliendo chorro del extintor. Todas las máquinas.</summary>
        public bool IsSpraying => netSpray.Value.w > 0.5f;
        /// <summary>Dónde cae el chorro (en el suelo). Todas las máquinas.</summary>
        public Vector3 SprayPoint => netSpray.Value;

        // Sin extintor en el inventario (gastado, robado...), el próximo que coja viene lleno.
        void ServerOnInventoryChanged()
        {
            if (!IsServer || foamSpent.Value <= 0f || inventory == null) return;
            for (int slot = 0; slot < inventory.Count; slot++)
                if (inventory.GetItemAt(slot)?.Effect is FoamExtinguisherEffect) return;
            foamSpent.Value = 0f;
        }

        // Chile (invulnerable) y hongo (controles invertidos): hasta cuándo, en reloj del servidor. Los escribe el
        // servidor; así los efectos (ItemStatusAura) y el HUD lo saben en todas las máquinas.
        readonly NetworkVariable<double> chiliEndTime = new(0);
        readonly NetworkVariable<double> controlsInvertedEndTime = new(0);

        /// <summary>Segundos que le quedan al chile (invulnerable). Todas las máquinas.</summary>
        public float ChiliRemaining => IsSpawned ? Mathf.Max(0f, (float)(chiliEndTime.Value - Racoon.GameClock.Now)) : 0f;
        public bool IsChiliActive => ChiliRemaining > 0f;
        /// <summary>Segundos que le quedan con los controles invertidos (hongo). Todas las máquinas.</summary>
        public float ControlsInvertedRemaining =>
            IsSpawned ? Mathf.Max(0f, (float)(controlsInvertedEndTime.Value - Racoon.GameClock.Now)) : 0f;

        /// <summary>Mantiene Usar con un objeto equipado: apuntando, lo usará al soltar. Solo tiene sentido en el dueño.</summary>
        public bool IsAimingItem => aimingItem;
        /// <summary>Apuntando con el stick hacia atrás: al soltar, el objeto cae detrás. Solo tiene sentido en el dueño.</summary>
        public bool IsAimingBehind => false;
        /// <summary>Mantiene Apuntar con un objeto que se lanza: el stick mueve el punto de caída. Solo tiene sentido en el dueño.</summary>
        public bool IsAimingTarget => aimingTarget;
        /// <summary>Punto de caída elegido (la altura la pone quien lanza, según el suelo). Solo tiene sentido en el dueño.</summary>
        public Vector3 AimTarget => transform.position + AimOffset;
        /// <summary>Rival al que se engancha la asistencia del mando ahora mismo (null = ninguno). Solo tiene sentido en el dueño.</summary>
        public PlayerController AimAssistTarget => aimingTarget ? aimMagnetTarget : null;

        // Punto que se usa de verdad: el del stick, o el que lleva el imán si hay rival enganchado.
        Vector3 AimOffset => aimMagnetTarget != null ? aimAssistedOffset : aimTargetOffset;
        /// <summary>Radio del círculo hasta el que llega el punto de caída. Solo tiene sentido en el dueño.</summary>
        public float AimTargetRange => aimTargetRange;

        public bool ventilationLocked;

        /// <summary>
        /// Solo dueño. Si devuelve true, el botón de objeto lo ha gastado otra cosa y no se usa el objeto equipado
        /// (p. ej. AntifasCloak: estando invisible, ese botón roba al rival cercano).
        /// </summary>
        public Func<bool> UseItemOverride;

        public PlayerInventory Inventory => inventory;
        public PlayerInputHandler InputHandler => input;

        static readonly Collider[] overlapBuffer = new Collider[16];

        Rigidbody body;
        CapsuleCollider capsule;
        PlayerInputHandler input;
        PlayerInventory inventory;
        PlayerLoot playerLoot;
        VentilationPlayer ventilation;
        NetworkTransform networkTransform;
        Transform cameraTransform;

        // Lo calcula Update (input, a ritmo de frames) y lo aplica FixedUpdate (física).
        Vector3 desiredVelocity;
        Vector3 desiredDirection;
        Vector3 moveVelocity;
        Vector3 knockbackVelocity;
        float stamina;
        float staminaRegenTimer;
        bool exhausted;
        float actionTimer;
        float punchHitTimer = -1f;
        // Solo para gizmos: última comprobación del golpe (dueño).
        float lastPunchCheckTime = float.NegativeInfinity;
        bool lastPunchConnected;
        Vector3 dashDirection;
        float dashCooldownTimer;
        float punchCooldownTimer;
        bool infiniteDashActive;
        float infiniteDashTimer;
        float infiniteDashDuration;
        // Solo servidor: hasta cuándo dura la bebida energética.
        float serverEnergyEndTime = -1f;
        // Dueño: segundos que le quedan de chile (invulnerable) y de controles invertidos (hongo).
        float chiliTimer;
        float invertedTimer;

        bool itemRecoveryRequired;
        float itemRecoveryProgress;
        // Tiempo que le queda patinando y girando tras pisar un plátano.
        float slipTimer;
        // Mantiene Usar con un objeto: apunta y lo usa al soltar (dueño).
        bool aimingItem;
        float itemHoldTimer;
        // Mantiene Apuntar: el stick mueve el punto de caída, relativo al jugador (dueño).
        bool aimingTarget;
        // Uso continuo (extintor): a dónde va el chorro (persigue al punto apuntado), espera hasta la siguiente ración y
        // último frame en el que ha salido (si se deja de rociar por lo que sea, LateUpdate lo apaga).
        Vector3 sprayOffset;
        float sprayTimer;
        int sprayFrame = -1;
        float lastSprayTime = -10f;
        // Espuma pisada: lo que frena y cuánto le queda de estar pringado al salir (dueño).
        float foamSlow = 1f, foamStickTimer;
        // Dirección del stick derecho al pulsar el botón de objeto (cero = no se estaba apuntando): el objeto sale hacia
        // ahí en vez de hacia donde mira el cuerpo, sin dar la vuelta (dueño).
        Vector3 preAimDirection;
        Vector3 aimTargetOffset;
        float aimTargetRange;
        // Asistencia del mando: rival enganchado, dónde estaba el frame anterior y punto final tras el imán.
        PlayerController aimMagnetTarget;
        Vector3 aimMagnetLastPosition, aimLastPlayerPosition;
        Vector3 aimAssistedOffset;
        Vector3 aimAssistedVelocity;
        float aimMagnetPull;
        // Autoapuntado de golpe/recoger: mira hacia aquí mientras dura el temporizador.
        Vector3 aimAssistDirection;
        float aimAssistTimer;
        float lastBounceTime = float.NegativeInfinity;

        // Golpe cargado (dueño).
        bool chargingPunch;
        float punchChargeTimer;
        // El puñetazo en curso salió cargado; lo usa OwnerCheckPunchHit.
        bool releasedPunchCharged;
        // Nivel del puñetazo soltado: 0 normal, 1 medio cargado, 2 cargado (derriba).
        byte releasedPunchLevel;
        bool chargeLevel1Notified;
        // Tras levantarse machacando Dash, las pulsaciones que sobran no hacen dash (cada una lo reinicia).
        float recoveryDashLockTimer;

        // Canales de audio propios (AudioManager.PlayChannel): se pueden cortar sin parar el resto de SFX.
        string chargeSfxChannel, dizzySfxChannel;
        bool chargeSfxStarted;
        bool chargeReadyNotified;

        // Inmunidad a objetos que tumban tras levantarse (dueño).
        float stunImmunityTimer;

        // Buffer de input (dueño): la última pulsación que no pudo salir y hasta cuándo se intenta.
        enum BufferedAction : byte { None, Punch, Dash, Interact, UseItem }
        BufferedAction bufferedAction;
        float bufferedActionTimer;
        float lastStaminaRefusedTime = float.NegativeInfinity;

        // Combo recibido (lo lleva el dueño de la víctima, que es quien resuelve los golpes).
        int comboHits;
        float lastHitTime = float.NegativeInfinity;
        bool stunInvulnerable;
        float pendingRecoveryInvulnerability;
        float recoveryInvulnerabilityTimer;

        // Servidor: anti-spam de RPCs de golpe (cliente modificado o ráfagas por latencia).
        float lastServerPunchTime = float.NegativeInfinity;

        // Solo para gizmos: último golpe recibido (todos los clientes).
        int debugComboHits;
        float debugLastHitTime = float.NegativeInfinity;

        // Velocidad vista desde esta máquina (también en rivales, cuyo Rigidbody es kinematic): para el autoapuntado.
        Vector3 observedPosition;
        Vector3 observedVelocity;
        bool hasObservedPosition;

        /// <summary>Velocidad horizontal suavizada, medida por el movimiento del transform. Vale en todos los clientes.</summary>
        public Vector3 ObservedVelocity => observedVelocity;

        bool IsInAction => actionTimer > 0f;
        // Stick de movimiento; con el hongo, al revés (también el dash y el autoapuntado, que lo leen).
        Vector2 MoveInput => invertedTimer > 0f ? -input.Move : input.Move;
        // Solo en el dueño (el estado lo escribe él, así que su copia siempre está al día).
        bool IsStunned => IsInAction && State.IsStun();
        bool IsDashing => IsInAction && State == PlayerState.Dash;

        void Awake()
        {
            // Despertador-mina pegado: modelo, temblor, sonido y vibración (no es de red: lo manda AlarmRemaining).
            if (!TryGetComponent(out PlayerAlarmStuck _)) gameObject.AddComponent<PlayerAlarmStuck>();
            // Chorro del extintor y pisadas en la espuma (tampoco es de red).
            if (!TryGetComponent(out PlayerFoamFX _)) gameObject.AddComponent<PlayerFoamFX>();
            body = GetComponent<Rigidbody>();
            capsule = GetComponent<CapsuleCollider>();
            input = GetComponent<PlayerInputHandler>();
            inventory = GetComponent<PlayerInventory>();
            playerLoot = GetComponent<PlayerLoot>();
            ventilation = GetComponent<VentilationPlayer>();
            networkTransform = GetComponent<NetworkTransform>();
            // Número del combo («1/3», «2/3») encima de quien recibe golpes ligeros.
            if (!TryGetComponent(out Racoon.VFX.HitComboPopup _)) gameObject.AddComponent<Racoon.VFX.HitComboPopup>();
            chargeSfxChannel = "PunchCharge" + GetInstanceID();
            dizzySfxChannel = "Dizzy" + GetInstanceID();
        }

        // ---------------- Ciclo de vida de red ----------------

        public override void OnNetworkSpawn()
        {
            netState.OnValueChanged += OnNetStateChanged;
            TargetGroupRegistry.Register(transform, cameraWeight, cameraRadius);

            if (networkTransform != null && networkTransform.AuthorityMode != NetworkTransform.AuthorityModes.Owner)
                Debug.LogWarning("El NetworkTransform del jugador debe estar en Authority Mode = Owner.", this);
            if (!TryGetComponent(out NetworkRigidbody networkRigidbody) || !networkRigidbody.UseRigidBodyForMotion)
                Debug.LogWarning("Falta NetworkRigidbody con 'Use Rigid Body For Motion' activado.", this);

            input.SetInputEnabled(IsOwner && !localInputPaused);
            if (IsOwner && !localPlayers.Contains(this)) localPlayers.Add(this);
            if (!allPlayers.Contains(this)) allPlayers.Add(this);
            if (IsServer && inventory != null) inventory.InventoryChanged += ServerOnInventoryChanged;
            if (hitCollider != null) hitColliderOwners[hitCollider] = this;
            AnySpawned?.Invoke(this);
            if (!IsOwner) return;

            // La IA no es «el jugador local»; de las personas, la del hueco más bajo (P1).
            if (!isAI && (Local == null || !Local.IsSpawned || Local.localSlot > localSlot)) Local = this;
            stamina = maxStamina;
            staminaNormalized.Value = 1f;
            input.InteractPressed += OnInteractPressed;
            input.SwitchItemPressed += OnSwitchItemPressed;
            input.UsePressed += OnUsePressed;
            input.UseItemPressed += OnUseItemPressed;
            input.DashPressed += OnDashPressed;
            input.InputReset += OnInputReset;
            if (!isAI) LocalPlayerSpawned?.Invoke(this);
        }

        public override void OnNetworkDespawn()
        {
            netState.OnValueChanged -= OnNetStateChanged;
            TargetGroupRegistry.Unregister(transform);
            input.SetInputEnabled(false);
            localPlayers.Remove(this);
            allPlayers.Remove(this);
            if (inventory != null) inventory.InventoryChanged -= ServerOnInventoryChanged;
            if (hitCollider != null && hitColliderOwners.TryGetValue(hitCollider, out PlayerController owner) && owner == this)
                hitColliderOwners.Remove(hitCollider);

            if (!IsOwner) return;
            input.InteractPressed -= OnInteractPressed;
            input.SwitchItemPressed -= OnSwitchItemPressed;
            input.UsePressed -= OnUsePressed;
            input.UseItemPressed -= OnUseItemPressed;
            input.DashPressed -= OnDashPressed;
            input.InputReset -= OnInputReset;
            if (Local == this) Local = null;
            if (AudioManager.Current != null)
            {
                AudioManager.Current.StopChannel(chargeSfxChannel);
                AudioManager.Current.StopChannel(dizzySfxChannel);
            }
        }

        void OnNetStateChanged(NetState previous, NetState current)
        {
            if (previous.State != current.State)
                StateChanged?.Invoke(previous.State, current.State);
            if (previous.ActionSequence != current.ActionSequence && current.State.IsAction())
            {
                ActionStarted?.Invoke(current.State);
                // El «fiuu» del puñetazo de un rival, desde donde está (el dueño ya lo oye en ReleasePunch).
                if (!IsOwner && current.State == PlayerState.Punch && AudioManager.Instance != null)
                    AudioManager.Instance.PlaySFXAt(SfxId.PunchHit, transform.position, remoteActionVolume);
            }
            if (previous.ChargingPunch != current.ChargingPunch)
                ChargingPunchChanged?.Invoke(current.ChargingPunch);
        }

        // ---------------- Bucle del dueño ----------------

        void Update()
        {
            if (!IsSpawned || !IsOwner) return;
            float dt = Time.deltaTime;

            // Los efectos con duración (chile, bebida, hongo, cooldowns, i-frames) corren SIEMPRE, también dentro de
            // una ventilación: si no, se congelaban y se desincronizaban con el servidor
            // (p. ej. el chile seguía dando invulnerabilidad cuando el servidor ya lo daba por acabado).
            TickStatusTimers(dt);

            // Ventilación: sin el input y la lógica de juego habituales, pero los tiempos siguen corriendo.
            if (ventilationLocked)
            {
                if (actionTimer > 0f) actionTimer -= dt;
                UpdateStamina(false, dt);
                UpdateInvulnerability();

                desiredVelocity = Vector3.zero;
                desiredDirection = Vector3.zero;
                moveVelocity = Vector3.zero;
                knockbackVelocity = Vector3.zero;
                if (input.InteractHeld)
                    interactRepeatTimer = interactRepeatInterval;

                return;
            }

            if (interactRepeatTimer > 0f)
                interactRepeatTimer -= dt;

            // Si mantiene Interact, sigue saqueando automáticamente
            // cuando termina la interacción anterior.
            if (input.InteractHeld &&
                !IsInAction &&
                !itemRecoveryRequired &&
                !chargingPunch &&
                !aimingItem &&
                !aimingTarget &&
                interactRepeatTimer <= 0f &&
                HasRepeatableTargetNearby())
            {
                AssistInteract();
                StartAction(PlayerState.Interact, interactDuration * ActionTimeScale);
                interactRepeatTimer = interactRepeatInterval * ActionTimeScale;
                RepeatInteractRpc(InteractForward);
            }

            // Control del temporizador de acción limpio
            if (actionTimer > 0f) actionTimer -= dt;

            UpdateItemRecovery(dt);
            // Al recuperar el control tras un golpe empiezan sus i-frames de recuperación.
            if (pendingRecoveryInvulnerability > 0f && !IsInAction)
            {
                recoveryInvulnerabilityTimer = pendingRecoveryInvulnerability;
                pendingRecoveryInvulnerability = 0f;
            }
            if (punchHitTimer >= 0f)
            {
                punchHitTimer -= dt;
                if (punchHitTimer < 0f) OwnerCheckPunchHit();
            }
            UpdateInputBuffer(dt);
            UpdatePunchCharge(dt);
            UpdateItemAim(dt);

            UpdateInvulnerability();

            Vector2 move = MoveInput;
            // Saqueando una nevera (LootPoint exclusiva) se queda quieto mientras mantiene: así no se abren y cierran
            // las puertas de varias a la vez.
            if (input.InteractHeld && LootPoint.IsInUseBy(PlayerKey)) move = Vector2.zero;
            bool hasMoveInput = move.sqrMagnitude > moveDeadzone * moveDeadzone;
            // El puñetazo va por el tren superior (capa UpperBody): las piernas siguen andando o corriendo.
            bool upperBodyAction = IsInAction && State == PlayerState.Punch;
            // Usar un objeto tampoco frena: sale con el tren superior a velocidad completa.
            bool itemAction = IsInAction && State == PlayerState.UseItem;
            // Con el despertador pegado no se puede correr (y anda más lento, abajo): pesa y no deja de sonar.
            bool alarmed = IsAlarmStuck;
            bool inFoam = UpdateFoamSlow(dt);
            bool isRunning = hasMoveInput && input.RunHeld && (!IsInAction || upperBodyAction || itemAction) &&
                             !exhausted && stamina > 0f && !alarmed &&
                             // Ni dentro de la espuma ni sujetando el chorro se puede correr.
                             !inFoam && !IsSpraying;

            UpdateStamina(isRunning, dt);

            // Solo se calcula la intención; la física se aplica en FixedUpdate.
            if (IsStunned || itemRecoveryRequired)
            {
                // Sin control: solo actúa el knockback.
                desiredDirection = desiredVelocity = Vector3.zero;
            }
            else if (IsDashing)
            {
                // La velocidad del dash la pone FixedUpdate.
                desiredDirection = dashDirection;
                desiredVelocity = Vector3.zero;
            }
            else
            {
                if (!hasMoveInput) move = Vector2.zero;
                desiredDirection = GetCameraRelativeDirection(move);
                Vector3 moveDirection = desiredDirection;

                // Apuntando a mano: se mueve libremente pero mira hacia el punto de caída.
                if (aimingTarget && AimOffset.sqrMagnitude > 0.01f) desiredDirection = AimOffset.normalized;
                // Recién enganchado por el autoapuntado: sigue mirando al objetivo un momento.
                else if (aimAssistTimer > 0f) desiredDirection = aimAssistDirection;

                float targetSpeed =
                    (isRunning ? runSpeed : walkSpeed) *
                    move.magnitude *
                    WeightLerp(fullBagSpeedMultiplier);
                if (alarmed) targetSpeed *= alarmSpeedMultiplier.Value;
                // Espuma del extintor: se puede cruzar, pero cuesta (y al salir sigue pringado un momento).
                targetSpeed *= FoamMultiplier;
                // Rociando: el chorro empuja; avanzar contra él cuesta más que retroceder.
                if (IsSpraying)
                    targetSpeed *= Mathf.Lerp(sprayMoveMultiplier.y, sprayMoveMultiplier.x,
                        Vector3.Dot(moveDirection, sprayOffset.normalized) * 0.5f + 0.5f);
                if (upperBodyAction) targetSpeed *= punchMoveMultiplier;
                else if (IsInAction && !itemAction) targetSpeed *= actionMoveMultiplier;
                desiredVelocity = moveDirection * targetSpeed;
            }

            if (!IsInAction && !itemRecoveryRequired)
                SetLocomotionState(!hasMoveInput ? PlayerState.Idle : isRunning ? PlayerState.Run : PlayerState.Walk);
        }

        // Lo que frena la espuma ahora mismo: entero dentro y soltándose poco a poco al salir.
        float FoamMultiplier => foamStickTimer > 0f && foamStickTime > 0f
            ? Mathf.Lerp(1f, foamSlow, Mathf.Clamp01(foamStickTimer / foamStickTime * 1.6f))
            : 1f;

        // true = tiene los pies en la espuma.
        bool UpdateFoamSlow(float dt)
        {
            float here = FoamWall.SpeedMultiplierAt(transform.position);
            if (here < 1f)
            {
                foamSlow = here;
                foamStickTimer = Mathf.Max(foamStickTime, 0.01f);
                return true;
            }
            if (foamStickTimer > 0f) foamStickTimer -= dt;
            return false;
        }

        void TickStatusTimers(float dt)
        {
            if (aimAssistTimer > 0f) aimAssistTimer -= dt;
            if (dashCooldownTimer > 0f) dashCooldownTimer -= dt;
            if (infiniteDashTimer > 0f)
            {
                infiniteDashTimer -= dt;

                if (infiniteDashTimer <= 0f)
                {
                    infiniteDashTimer = 0f;
                    infiniteDashActive = false;
                    energyDrinkVisible.Value = false;
                }
            }
            if (punchCooldownTimer > 0f) punchCooldownTimer -= dt;
            if (chiliTimer > 0f) chiliTimer -= dt;
            if (invertedTimer > 0f) invertedTimer -= dt;
            if (recoveryDashLockTimer > 0f) recoveryDashLockTimer -= dt;
            if (recoveryInvulnerabilityTimer > 0f) recoveryInvulnerabilityTimer -= dt;
            if (stunImmunityTimer > 0f) stunImmunityTimer -= dt;
        }

        void UpdateStamina(bool isRunning, float dt)
        {
            // Bebida energética: estamina infinita, siempre llena.
            if (infiniteDashActive)
            {
                stamina = maxStamina;
                exhausted = false;
                staminaRegenTimer = 0f;
                staminaNormalized.Value = 1f;
                return;
            }

            if (isRunning)
            {
                SpendStamina(staminaDrainPerSecond * dt);
            }
            else if (staminaRegenTimer > 0f)
            {
                staminaRegenTimer -= dt;
            }
            else
            {
                stamina = Mathf.Min(maxStamina, stamina + staminaRegenPerSecond * dt);
                if (exhausted && stamina >= maxStamina * exhaustedRecoverThreshold) exhausted = false;
            }

            // La NetworkVariable solo se envía en cada tick de red si cambió, no cada frame.
            staminaNormalized.Value = stamina / maxStamina;
        }

        // 1 con la bolsa vacía → fullBagValue con la bolsa llena.
        float WeightLerp(float fullBagValue) =>
            playerLoot != null ? Mathf.Lerp(1f, fullBagValue, playerLoot.WeightNormalized) : 1f;

        /// <summary>Coste de estamina (fracción de la máxima) ya multiplicado por el peso de la bolsa.</summary>
        float StaminaCost(float fraction) => fraction * maxStamina * WeightLerp(fullBagStaminaCostMultiplier);

        bool HasStaminaFor(float cost) => cost <= 0f || infiniteDashActive || (!exhausted && stamina >= cost);

        /// <summary>Gasta estamina (con el multiplicador del peso), retrasa la regeneración y agota al llegar a 0.</summary>
        void SpendStamina(float amount)
        {
            if (amount <= 0f || infiniteDashActive) return;
            stamina -= amount * WeightLerp(fullBagStaminaCostMultiplier);
            staminaRegenTimer = staminaRegenDelay;
            if (stamina <= 0f)
            {
                stamina = 0f;
                exhausted = true;
            }
            staminaNormalized.Value = stamina / maxStamina;
        }

        void UpdateItemRecovery(float dt)
        {
            if (!itemRecoveryRequired)
                return;

            // Sin pulsar, el progreso se va vaciando: hay que machacar, no basta con pulsar de vez en cuando.
            itemRecoveryProgress = Mathf.Max(0f, itemRecoveryProgress - itemRecoveryDecayPerSecond * dt);

            // Se levanta cuando ha terminado el aturdimiento obligatorio Y ha llenado el progreso.
            if (actionTimer <= 0f && itemRecoveryProgress >= 1f)
                FinishItemRecovery();
        }

        // Cada Dash pulsado mientras está tirado (las pulsaciones durante el aturdimiento también cuentan).
        void OnItemRecoveryMash()
        {
            itemRecoveryProgress = Mathf.Min(1f, itemRecoveryProgress + 1f / itemRecoveryPresses);
            ItemRecoveryMashed?.Invoke(itemRecoveryProgress);
            if (actionTimer <= 0f && itemRecoveryProgress >= 1f)
                FinishItemRecovery();
        }

        void FinishItemRecovery()
        {
            itemRecoveryProgress = 0f;
            itemRecoveryRequired = false;

            // Pequeño salto al levantarse.
            if (!body.isKinematic)
            {
                Vector3 velocity = body.linearVelocity;

                body.linearVelocity = new Vector3(
                    velocity.x,
                    itemRecoveryJumpVelocity,
                    velocity.z
                );
            }

            SetLocomotionState(PlayerState.Idle);
            // Las pulsaciones que sobran al levantarse no deben convertirse en un dash.
            recoveryDashLockTimer = recoveryDashLock;
            // Un respiro al levantarse: ni otro objeto le tumba ni le pueden rematar de inmediato.
            stunImmunityTimer = itemRecoveryStunImmunity;
            recoveryInvulnerabilityTimer = Mathf.Max(recoveryInvulnerabilityTimer, itemRecoveryInvulnerability);
            UpdateInvulnerability();
            ItemRecoveryFinished?.Invoke();

            // Parar el sonido del plátano/mareo en el momento exacto en que te levantas con éxito
            // (solo su canal: el resto de SFX que estén sonando siguen).
            if (AudioManager.Current != null) AudioManager.Current.StopChannel(dizzySfxChannel);
        }

        // ---------------- Golpe cargado ----------------

        void UpdatePunchCharge(float dt)
        {
            if (!chargingPunch) return;

            // Algo le ha quitado el control (golpe, objeto...): se pierde la carga.
            if (IsInAction || itemRecoveryRequired)
            {
                CancelPunchCharge();
                return;
            }
            punchChargeTimer += dt;
            // Primer nivel: aviso más suave (sonido y texto) de que ya pega más fuerte.
            if (!chargeLevel1Notified && chargeTimeLevel1 > chargeThreshold && chargeTimeLevel1 < punchChargeTime &&
                punchChargeTimer >= chargeTimeLevel1)
            {
                chargeLevel1Notified = true;
                if (IsLocalHuman)
                {
                    chargeLevel1Sfx.Play2D();
                    Racoon.VFX.WorldPopupText.Spawn(transform.position + Vector3.up * 2.2f,
                        Racoon.UI.Localization.Loc.T("hud.charge1"), new Color(1f, 0.8f, 0.35f), 0.8f, 0.5f, 0.5f, transform);
                }
            }
            // Carga completa: aviso claro (sonido + pulso de vibración) para soltar en el momento justo.
            if (!chargeReadyNotified && punchChargeTimer >= punchChargeTime)
            {
                chargeReadyNotified = true;
                PunchChargeReady?.Invoke();
                // La vibración la pone PlayerHaptics (clic doble + gatillo L2), a la vez que este sonido.
                if (IsLocalHuman) chargeReadySfx.Play2D();
            }
            // Solo se replica al pasar el toque: así un puñetazo rápido no enciende el VFX de carga en los demás.
            if (punchChargeTimer >= chargeThreshold)
            {
                SetChargingPunchReplicated(true);
                // Sonido de carga: una vez al empezar a cargar de verdad (antes se lanzaba un PlayOneShot por frame y
                // se apilaban decenas). Va en su canal para poder cortarlo al soltar o al perder la carga.
                if (!chargeSfxStarted && IsLocalHuman && AudioManager.Instance != null)
                {
                    chargeSfxStarted = true;
                    AudioManager.Instance.PlayChannel(chargeSfxChannel, SfxId.RacMad);
                }
            }
            if (!input.UseHeld) ReleasePunch();
        }

        void SetChargingPunchReplicated(bool charging)
        {
            NetState value = netState.Value;
            if (value.ChargingPunch == charging) return;
            value.ChargingPunch = charging;
            netState.Value = value;
        }

        void CancelPunchCharge()
        {
            chargingPunch = false;
            punchChargeTimer = 0f;
            chargeReadyNotified = false;
            chargeLevel1Notified = false;
            SetChargingPunchReplicated(false);
            // Solo el canal de la carga: antes era sfxSource.Stop(), que cortaba TODOS los SFX del juego
            // (el mareo del plátano, el despertador, otros jugadores...) en cada puñetazo o golpe recibido.
            if (chargeSfxStarted && AudioManager.Current != null) AudioManager.Current.StopChannel(chargeSfxChannel);
            chargeSfxStarted = false;
        }

        // El input se ha soltado de golpe sin que el jugador soltara nada (pausa, cuenta atrás, final de partida,
        // mando desconectado, cambio de dispositivo): se cancela la carga y el apuntado SIN golpear ni lanzar.
        void OnInputReset()
        {
            ClearInputBuffer();
            if (chargingPunch) CancelPunchCharge();
            if (aimingItem || aimingTarget)
            {
                aimingItem = false;
                aimingTarget = false;
                ClearAimMagnet();
            }
        }

        void ReleasePunch()
        {
            // Todo o nada: con la carga completa es un golpe fuerte (naranja); antes, un puñetazo normal.
            // Tres niveles: normal, medio (más empuje y vale por más golpes del combo) y cargado (derriba).
            bool charged = punchChargeTimer >= punchChargeTime;
            bool level1 = !charged && chargeTimeLevel1 > chargeThreshold && punchChargeTimer >= chargeTimeLevel1;
            releasedPunchLevel = (byte)(charged ? 2 : level1 ? 1 : 0);
            CancelPunchCharge();

            // Se cobra al soltar: el normal más el extra si va cargado (la mitad en el nivel medio).
            float extra = charged ? chargedPunchExtraStaminaCost : level1 ? chargedPunchExtraStaminaCost * 0.5f : 0f;
            SpendStamina((punchStaminaCost + extra) * maxStamina);

            CancelRecoveryInvulnerability();
            AssistPunch();
            releasedPunchCharged = charged;
            StartAction(PlayerState.Punch, punchDuration, charged);
            punchHitTimer = punchHitDelay;
            punchCooldownTimer = punchDuration + punchCooldown;
            // La persona que golpea lo oye en 2D; un bot (dueño el host), desde donde está.
            if (AudioManager.Instance != null)
            {
                if (IsLocalHuman) AudioManager.Instance.PlaySFX(SfxId.PunchHit);
                else AudioManager.Instance.PlaySFXAt(SfxId.PunchHit, transform.position, remoteActionVolume);
            }
        }

        // ---------------- Usar objeto (apuntar mientras se mantiene, usar al soltar) ----------------

        // Botón de objeto: un toque lanza con autoapuntado al rival más cercano dentro del alcance (si no hay,
        // hacia delante). Mantenido pasa a apuntar a mano (ratón o stick derecho) y el autoapuntado se pierde.
        // Apuntar no gasta nada y no frena: se puede andar mientras.
        void LateUpdate()
        {
            Vector3 position = transform.position;
            float dt = Time.deltaTime;
            if (hasObservedPosition && dt > 0f)
            {
                Vector3 velocity = Vector3.ProjectOnPlane((position - observedPosition) / dt, Vector3.up);
                // Suavizado corto: quita el ruido de la interpolación de red sin ir muy por detrás.
                observedVelocity = Vector3.Lerp(observedVelocity, velocity, 1f - Mathf.Exp(-20f * dt));
            }
            observedPosition = position;
            hasObservedPosition = true;

            // Ha dejado de rociar este frame (soltar, golpe, cambio de objeto, conducto...).
            if (IsSpawned && IsOwner && IsSpraying && sprayFrame != Time.frameCount) netSpray.Value = Vector4.zero;
        }

        void UpdateItemAim(float dt)
        {
            if (!aimingItem) return;

            // Algo le ha quitado el control (golpe, plátano, dash...) o ya no tiene el objeto: se cancela sin gastarlo.
            if (IsInAction || itemRecoveryRequired || !inventory.HasEquipped)
            {
                aimingItem = false;
                aimingTarget = false;
                return;
            }

            ItemData equipped = inventory.EquippedItem;
            aimTargetRange = equipped != null && equipped.Effect != null ? equipped.Effect.MaxAimRange : 0f;
            itemHoldTimer += dt;

            if (equipped != null && equipped.Effect != null && equipped.Effect.ContinuousUse)
            {
                UpdateContinuousUse(dt, equipped);
                return;
            }

            // Lo último que marque el stick antes de pasar a apuntar a mano también cuenta.
            if (!aimingTarget)
            {
                Vector3 stickNow = StickAimDirection();
                if (stickNow != Vector3.zero) preAimDirection = stickNow;
            }

            if (input.UseItemHeld)
            {
                if (!aimingTarget && aimTargetRange > 0f && itemHoldTimer >= manualAimDelay)
                {
                    aimingTarget = true;
                    aimTargetOffset = AimStartDirection() * Mathf.Min(aimTargetStartDistance, aimTargetRange);
                    ClearAimMagnet();
                    // Mando: si hay un rival delante al alcance, el punto empieza encima de él.
                    if (!input.UsingMouse && preAimDirection == Vector3.zero && equipped.Effect.AimAssist && TryFindAimStartTarget(equipped, out PlayerController startVictim))
                    {
                        aimTargetOffset = ClampAimOffset(PredictAimPoint(equipped, startVictim) - transform.position);
                        aimMagnetTarget = startVictim;
                        aimMagnetLastPosition = startVictim.transform.position;
                        aimAssistedOffset = aimTargetOffset;
                        aimMagnetPull = 1f;
                    }
                    aimLastPlayerPosition = transform.position;
                }
                if (aimingTarget) UpdateManualAimPoint(dt, equipped);
                return;
            }

            bool hasTarget = aimingTarget;
            Vector3 target = AimTarget;
            if (!hasTarget && aimTargetRange > 0f && equipped != null && equipped.Effect != null && equipped.Effect.AimAssist &&
                TryFindAutoAimTarget(equipped, aimTargetRange, out Vector3 autoTarget, preAimDirection))
            {
                hasTarget = true;
                target = autoTarget;
            }
            // Toque con el stick derecho apuntando y sin rival hacia ahí: sale en esa dirección, no hacia delante.
            else if (!hasTarget && preAimDirection != Vector3.zero && aimTargetRange > 0f)
            {
                hasTarget = true;
                target = transform.position + preAimDirection * Mathf.Min(aimTargetStartDistance, aimTargetRange);
            }
            preAimDirection = Vector3.zero;

            aimingItem = false;
            aimingTarget = false;
            ClearAimMagnet();
            CancelRecoveryInvulnerability();
            StartAction(PlayerState.UseItem, useItemDuration);
            UseItemRpc(false, hasTarget, target);
        }

        // Uso continuo (extintor): mientras se mantiene, se apunta a mano desde el primer momento y sale el chorro, que
        // persigue al punto y gasta por tiempo, se mueva o no. Al soltar, se acaba: no hay uso «al soltar».
        void UpdateContinuousUse(float dt, ItemData equipped)
        {
            ItemEffect effect = equipped.Effect;
            if (!input.UseItemHeld)
            {
                aimingItem = false;
                aimingTarget = false;
                ClearAimMagnet();
                return;
            }

            bool started = !aimingTarget;
            if (started)
            {
                aimingTarget = true;
                sprayTimer = 0f;
                ClearAimMagnet();
                float start = effect is FoamExtinguisherEffect foam ? foam.StartDistance : aimTargetStartDistance;
                aimTargetOffset = AimStartDirection() * Mathf.Min(start, aimTargetRange);
                aimLastPlayerPosition = transform.position;
            }
            UpdateManualAimPoint(dt, equipped);
            sprayOffset = started ? AimOffset : Vector3.MoveTowards(sprayOffset, AimOffset, effect.SpraySpeed * dt);

            if (IsInAction || FoamRemaining <= 0.001f) return;
            Vector3 target = transform.position + sprayOffset;
            if (!effect.TryGetSprayPreview(this, target, out Vector3 point, out _, out _)) return;

            // Empujón al abrir el chorro (no a cada toque seguido).
            if (Time.time - lastSprayTime > 0.4f) knockbackVelocity -= sprayOffset.normalized * sprayKick;
            lastSprayTime = Time.time;
            sprayFrame = Time.frameCount;
            netSpray.Value = new Vector4(point.x, point.y, point.z, 1f);

            sprayTimer -= dt;
            if (sprayTimer > 0f) return;
            sprayTimer = Mathf.Max(sprayTimer + effect.SprayInterval, 0f);
            SprayItemRpc(target);
        }

        // Ratón: el punto bajo el cursor (en el plano de los pies). Mando: el stick derecho marca dirección y distancia.
        void UpdateManualAimPoint(float dt, ItemData item)
        {
            Vector3 offset = aimTargetOffset;

            if (input.UsingMouse)
            {
                ClearAimMagnet();
                Camera cam = Camera.main;
                if (cam != null)
                {
                    Ray ray = cam.ScreenPointToRay(input.PointerPosition);
                    Plane ground = new(Vector3.up, transform.position);
                    if (ground.Raycast(ray, out float enter))
                        offset = Vector3.ProjectOnPlane(ray.GetPoint(enter) - transform.position, Vector3.up);
                }
                aimTargetOffset = ClampAimOffset(offset);
                return;
            }

            // Rival enganchado: si se mueve, el punto se mueve con él (el stick corrige encima).
            if (aimMagnetTarget != null && aimAssistFollow && IsAimAssistCandidate(aimMagnetTarget))
            {
                Vector3 moved = aimMagnetTarget.transform.position - aimMagnetLastPosition;
                Vector3 selfMoved = transform.position - aimLastPlayerPosition;
                offset += Vector3.ProjectOnPlane(moved - selfMoved, Vector3.up);
            }

            // El stick mueve el punto poco a poco (no lo coloca donde apunta): más control.
            // Encima de un rival va más lento, para no pasarse de largo.
            Vector2 stick = input.AimStick;
            if (stick.sqrMagnitude > moveDeadzone * moveDeadzone)
            {
                float speed = aimStickSpeed * (aimMagnetTarget != null ? Mathf.Lerp(1f, aimAssistFriction, aimMagnetPull) : 1f);
                offset += GetCameraRelativeDirection(stick) * (speed * dt);
            }

            aimTargetOffset = ClampAimOffset(offset);
            if (item != null && item.Effect != null && item.Effect.AimAssist) UpdateAimMagnet(dt, item);
            else ClearAimMagnet();
            aimLastPlayerPosition = transform.position;
        }

        Vector3 ClampAimOffset(Vector3 offset)
        {
            offset = Vector3.ProjectOnPlane(offset, Vector3.up);
            float distance = offset.magnitude;
            if (distance < 0.01f) return aimTargetOffset;
            return offset / distance * Mathf.Clamp(distance, Mathf.Min(aimTargetMinDistance, aimTargetRange), aimTargetRange);
        }

        // Imán: busca el rival (donde estará al caer) más cerca del punto del stick y tira del punto hacia él.
        void UpdateAimMagnet(float dt, ItemData item)
        {
            PlayerController previous = aimMagnetTarget;
            PlayerController best = null;
            Vector3 bestPoint = default;
            float bestDistance = float.MaxValue;
            Vector3 raw = transform.position + aimTargetOffset;

            if (aimAssistRadius > 0f && aimAssistStrength > 0f)
            {
                foreach (PlayerController other in allPlayers)
                {
                    if (!IsAimAssistCandidate(other)) continue;
                    Vector3 point = PredictAimPoint(item, other);
                    float distance = Vector3.ProjectOnPlane(point - raw, Vector3.up).magnitude;
                    // El que ya estaba enganchado aguanta un poco más (no salta entre dos rivales juntos).
                    float radius = other == previous ? aimAssistRadius * 1.25f : aimAssistRadius;
                    if (distance > radius || distance >= bestDistance) continue;
                    best = other;
                    bestPoint = point;
                    bestDistance = distance;
                }
            }

            if (best == null)
            {
                ClearAimMagnet();
                return;
            }

            if (best != previous)
            {
                // Recién enganchado: el suavizado sale desde el punto que se veía, sin saltos.
                aimAssistedOffset = previous != null ? aimAssistedOffset : aimTargetOffset;
                aimAssistedVelocity = Vector3.zero;
            }
            aimMagnetTarget = best;
            aimMagnetLastPosition = best.transform.position;

            float snap = Mathf.Min(aimAssistSnapRadius, aimAssistRadius);
            // Curva cúbica: tira fuerte casi hasta el borde y se apaga rápido al final (sin saltos).
            float edge = Mathf.InverseLerp(snap, aimAssistRadius, bestDistance);
            float pull = 1f - edge * edge * edge;
            aimMagnetPull = pull;
            Vector3 wanted = ClampAimOffset(Vector3.Lerp(aimTargetOffset, bestPoint - transform.position, pull * aimAssistStrength));
            aimAssistedOffset = aimAssistSmoothing > 0f
                ? Vector3.SmoothDamp(aimAssistedOffset, wanted, ref aimAssistedVelocity, aimAssistSmoothing, Mathf.Infinity, dt)
                : wanted;
        }

        void ClearAimMagnet()
        {
            aimMagnetTarget = null;
            aimAssistedVelocity = Vector3.zero;
        }

        bool IsAimAssistCandidate(PlayerController other)
        {
            // A un rival invisible (Antifas) o escondido en una ventilación no se le ayuda a apuntar; tampoco fuera del
            // alcance (con un poco de margen).
            if (other == null || other == this || !other.IsTargetable) return false;
            float reach = aimTargetRange + aimAssistRadius;
            return Vector3.ProjectOnPlane(other.transform.position - transform.position, Vector3.up).sqrMagnitude <= reach * reach;
        }

        // Rival al alcance más centrado delante del jugador (para el punto de salida al empezar a apuntar).
        bool TryFindAimStartTarget(ItemData item, out PlayerController victim)
        {
            victim = null;
            if (aimAssistStartAngle <= 0f) return false;
            Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            float bestAngle = aimAssistStartAngle;

            foreach (PlayerController other in allPlayers)
            {
                if (other == null || other == this || !other.IsTargetable) continue;
                Vector3 offset = Vector3.ProjectOnPlane(other.transform.position - transform.position, Vector3.up);
                if (offset.sqrMagnitude > aimTargetRange * aimTargetRange || offset.sqrMagnitude < 0.01f) continue;
                float angle = Vector3.Angle(forward, offset);
                if (angle > bestAngle) continue;
                bestAngle = angle;
                victim = other;
            }
            return victim != null;
        }

        // Dónde estará el rival cuando caiga el objeto (se adelanta según su velocidad).
        // Intercepción: el tiempo de vuelo depende de la distancia y la distancia del tiempo; converge en pocas vueltas.
        Vector3 PredictAimPoint(ItemData item, PlayerController victim)
        {
            Vector3 start = victim.transform.position;
            Vector3 velocity = victim.ObservedVelocity;
            Vector3 target = start;
            if (item != null && item.Effect != null && velocity.sqrMagnitude > 0.01f)
            {
                for (int i = 0; i < 6; i++)
                {
                    if (!item.Effect.TryGetFlightTime(this, target, out float flightTime)) break;
                    target = start + velocity * flightTime;
                }
            }
            return target;
        }

        // Rival más cercano dentro del alcance (en horizontal), adelantándose a donde estará cuando caiga el objeto.
        // Mando: dirección del stick derecho en el suelo (relativa a la cámara); cero si no se toca o con ratón.
        Vector3 StickAimDirection()
        {
            if (input.UsingMouse) return Vector3.zero;
            Vector2 stick = input.AimStick;
            return stick.sqrMagnitude > moveDeadzone * moveDeadzone ? GetCameraRelativeDirection(stick) : Vector3.zero;
        }

        // Hacia dónde empieza el punto al apuntar: lo que marcaba el stick al pulsar o, si no, hacia delante.
        Vector3 AimStartDirection() =>
            preAimDirection != Vector3.zero ? preAimDirection : Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;

        // Ángulo máximo (a cada lado) entre la dirección del stick y un rival para que el toque se le pegue (~40°).
        const float StickAutoAimCos = 0.77f;

        /// <param name="direction">Si no es cero, solo cuentan los rivales hacia ese lado (el stick derecho al pulsar).</param>
        bool TryFindAutoAimTarget(ItemData item, float range, out Vector3 target, Vector3 direction = default)
        {
            bool cone = direction != Vector3.zero;
            target = default;
            float best = range * range;
            PlayerController victim = null;

            foreach (PlayerController other in allPlayers)
            {
                // A un rival invisible (Antifas) o escondido en una ventilación no se le autoapunta.
                if (other == null || other == this || !other.IsTargetable) continue;
                Vector3 offset = Vector3.ProjectOnPlane(other.transform.position - transform.position, Vector3.up);
                float sqr = offset.sqrMagnitude;
                if (sqr > best) continue;
                if (cone && Vector3.Dot(offset.normalized, direction) < StickAutoAimCos) continue;
                best = sqr;
                victim = other;
            }

            bool found = victim != null;
            if (found) target = PredictAimPoint(item, victim);

            // En entrenamiento, el muñeco también es un objetivo del lanzamiento rápido.
            // Compite por distancia con los rivales reales, pero no necesita PlayerController.
            foreach (TrainingDummy dummy in FindObjectsByType<TrainingDummy>(FindObjectsSortMode.None))
            {
                if (!dummy.isActiveAndEnabled) continue;
                Vector3 point = dummy.AimPosition;
                Vector3 offset = Vector3.ProjectOnPlane(point - transform.position, Vector3.up);
                float sqr = offset.sqrMagnitude;
                if (sqr > best || (found && sqr >= best)) continue;
                if (cone && Vector3.Dot(offset.normalized, direction) < StickAutoAimCos) continue;
                best = sqr;
                target = point;
                found = true;
            }

            return found;
        }

        void UpdateInvulnerability()
        {
            // Derribado (o stun configurado como invulnerable) y al levantarse.
            // El chile también: nada le hace daño mientras dura.
            // Tirado por un objeto (plátano, palomitas) tampoco se le puede rematar: antes se le podía hacer el combo
            // entero en el suelo (derribo y loot incluidos) y el estado se mezclaba con HitStun.
            bool invulnerable = (IsStunned && stunInvulnerable) || itemRecoveryRequired ||
                                recoveryInvulnerabilityTimer > 0f || chiliTimer > 0f;
            if (!invulnerable && IsDashing && invincibilityDuration > 0f)
            {
                float elapsed = dashDuration - actionTimer;
                invulnerable = elapsed >= invincibilityStart && elapsed < invincibilityStart + invincibilityDuration;
            }
            SetInvulnerable(invulnerable);

            bool stunImmune = itemRecoveryRequired || stunImmunityTimer > 0f;
            NetState value = netState.Value;
            if (value.StunImmune != stunImmune)
            {
                value.StunImmune = stunImmune;
                netState.Value = value;
            }
        }

        // Atacar o hacer dash al levantarse gasta los i-frames de recuperación: no se puede
        // aprovechar la invulnerabilidad para pegar sin riesgo.
        void CancelRecoveryInvulnerability()
        {
            recoveryInvulnerabilityTimer = 0f;
            pendingRecoveryInvulnerability = 0f;
        }

        void SetInvulnerable(bool invulnerable)
        {
            NetState value = netState.Value;
            if (value.Invulnerable == invulnerable) return;
            value.Invulnerable = invulnerable;
            netState.Value = value;
        }

        void FixedUpdate()
        {
            if (!IsSpawned || !IsOwner || body.isKinematic)
                return;

            if (ventilationLocked)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                return;
            }

            float dt = Time.fixedDeltaTime;

            // =========================================================
            // MOVIMIENTO NORMAL
            // =========================================================

            Vector3 velocityNormal = body.linearVelocity;

            if (IsDashing)
            {
                float t = dashDuration > 0f
                    ? 1f - actionTimer / dashDuration
                    : 1f;

                // Con la bolsa cargada el dash es más lento (y por tanto más corto).
                moveVelocity =
                    dashDirection *
                    (dashSpeed * dashSpeedCurve.Evaluate(t) * WeightLerp(fullBagDashMultiplier) *
                     // La espuma también frena el dash, pero la mitad: es la forma de cruzarla.
                     Mathf.Lerp(1f, FoamMultiplier, 0.5f));
            }
            else
            {
                moveVelocity = SteerVelocity(moveVelocity, desiredVelocity, dt);
            }

            // Extintor: el chorro le empuja hacia atrás mientras sale (se queda en un empuje suave y constante).
            if (IsSpraying && sprayOffset.sqrMagnitude > 0.0001f)
                knockbackVelocity -= sprayOffset.normalized * (sprayPush * dt);

            // Resbalando en un plátano frena menos: patina más lejos que con un golpe.
            float damping = slipTimer > 0f ? slipDamping : knockbackDamping;
            knockbackVelocity = Vector3.Lerp(
                knockbackVelocity,
                Vector3.zero,
                1f - Mathf.Exp(-damping * dt)
            );

            Vector3 horizontalNormal =
                moveVelocity + knockbackVelocity;

            body.linearVelocity = new Vector3(
                horizontalNormal.x,
                velocityNormal.y,
                horizontalNormal.z
            );

            if (extraGravity > 0f)
                body.AddForce(
                    Vector3.down * extraGravity,
                    ForceMode.Acceleration
                );

            body.angularVelocity = Vector3.zero;

            // Resbalón: gira sobre sí mismo, rápido al principio y frenando (siempre da slipSpinTurns vueltas).
            if (slipTimer > 0f)
            {
                if (slipSpinTurns > 0f && slipDuration > 0f)
                {
                    float spinSpeed = 2f * 360f * slipSpinTurns / slipDuration * (slipTimer / slipDuration);
                    body.MoveRotation(body.rotation * Quaternion.Euler(0f, spinSpeed * dt, 0f));
                }
                slipTimer -= dt;
            }

            if (desiredDirection.sqrMagnitude > 0.0001f)
            {
                Quaternion targetRotation =
                    Quaternion.LookRotation(
                        desiredDirection,
                        Vector3.up
                    );

                // Cuanto más rápido va, más le cuesta girar el cuerpo (y con la bolsa llena, más).
                float turnRate = Mathf.Lerp(bodyTurnRate.x, bodyTurnRate.y, SpeedBlend(moveVelocity.magnitude)) *
                                 WeightLerp(fullBagAccelerationMultiplier);
                // Autoapuntado: giro muy rápido pero visible hacia el objetivo (antes era un salto instantáneo).
                if (aimAssistTimer > 0f) turnRate = Mathf.Max(turnRate, AimAssistTurnRate);
                body.MoveRotation(
                    IsDashing
                        ? targetRotation
                        : Quaternion.RotateTowards(
                            body.rotation,
                            targetRotation,
                            turnRate * dt
                        )
                );
            }
        }

        // 0 andando (o más despacio) → 1 corriendo.
        float SpeedBlend(float speed) => Mathf.InverseLerp(walkSpeed, runSpeed, speed);

        /// <summary>
        /// Movimiento con inercia: acelera y frena con ritmos distintos, la dirección de la velocidad gira hacia el
        /// input poco a poco (curvas, más abiertas cuanto más rápido) y, si se pide el sentido contrario, derrapa
        /// frenando antes de arrancar hacia el otro lado. El peso de la bolsa le quita aceleración y giro.
        /// </summary>
        Vector3 SteerVelocity(Vector3 current, Vector3 target, float dt)
        {
            float weight = WeightLerp(fullBagAccelerationMultiplier);
            float speed = current.magnitude;
            float targetSpeed = target.magnitude;

            // Sin input: frena en la dirección en la que iba.
            if (targetSpeed < 0.01f)
                return speed > 0.0001f ? current * (Mathf.MoveTowards(speed, 0f, groundDeceleration * dt) / speed) : Vector3.zero;

            Vector3 targetDirection = target / targetSpeed;

            // Arrancando desde parado: sale directamente hacia el input.
            if (speed < 0.2f)
                return targetDirection * Mathf.MoveTowards(speed, targetSpeed, groundAcceleration * weight * dt);

            Vector3 direction = current / speed;

            // Cambio de sentido: derrapa hasta casi pararse (el cuerpo ya se gira hacia el input en FixedUpdate).
            if (Vector3.Dot(direction, targetDirection) < reverseThreshold)
                return direction * Mathf.MoveTowards(speed, 0f, reverseDeceleration * dt);

            float turnRate = Mathf.Lerp(velocityTurnRate.x, velocityTurnRate.y, SpeedBlend(speed)) * weight;
            direction = Vector3.RotateTowards(direction, targetDirection, turnRate * Mathf.Deg2Rad * dt, 0f);
            float rate = targetSpeed > speed ? groundAcceleration * weight : groundDeceleration;
            return direction * Mathf.MoveTowards(speed, targetSpeed, rate * dt);
        }

        Vector3 GetCameraRelativeDirection(Vector2 move)
        {
            if (move == Vector2.zero) return Vector3.zero;

            if (cameraTransform == null && Camera.main != null) cameraTransform = Camera.main.transform;
            if (cameraTransform == null) return new Vector3(move.x, 0f, move.y).normalized;

            Vector3 forward = Vector3.ProjectOnPlane(cameraTransform.forward, Vector3.up);
            // Cámara mirando justo hacia abajo: usamos su "arriba" como adelante.
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.ProjectOnPlane(cameraTransform.up, Vector3.up);
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);

            return (forward * move.y + right * move.x).normalized;
        }

        void SetLocomotionState(PlayerState newState)
        {
            NetState value = netState.Value;
            if (value.State == newState) return;
            value.State = newState;
            netState.Value = value;
        }

        void StartAction(PlayerState action, float duration, bool chargedPunch = false)
        {
            // Antes de replicar: si un suscriptor de StateChanged falla, la acción no se pierde.
            actionTimer = duration;
            NetState value = netState.Value;
            value.State = action;
            value.ActionSequence++;
            value.ChargedPunch = chargedPunch;
            netState.Value = value;
        }

        /// <summary>Solo el dueño. Útil para respawns (el spawn inicial lo hace el servidor en la aprobación).</summary>
        public void Teleport(Vector3 position, Quaternion rotation)
        {
            // Teleport avisa a los demás de que no interpolen el salto de posición.
            if (networkTransform != null && networkTransform.CanCommitToTransform)
                networkTransform.Teleport(position, rotation, transform.localScale);
            else
                transform.SetPositionAndRotation(position, rotation);

            body.position = position;
            body.rotation = rotation;
            if (!body.isKinematic) body.linearVelocity = Vector3.zero;
            moveVelocity = knockbackVelocity = desiredVelocity = Vector3.zero;
            comboHits = 0;
            slipTimer = 0f;
            aimingItem = false;
            aimingTarget = false;
            aimMagnetTarget = null;
            aimAssistTimer = 0f;
            punchHitTimer = -1f;
            CancelPunchCharge();
            ClearInputBuffer();
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (IsOwner) TryCollisionBounce(collision);
        }

        // ---------------- Input (solo dueño) ----------------

        // ---- Buffer de input ----
        // Cada botón tiene un TryX que devuelve true si la pulsación «se ha gastado» (ha hecho algo, o no debe
        // repetirse: ruleta, sin estamina...) y false si ahora no puede por algo pasajero (otra acción, cooldown).
        // Lo que no sale se guarda inputBufferTime segundos y se reintenta cada frame: pulsar justo antes de que acabe
        // un golpe o un dash ya no se pierde.

        void BufferAction(BufferedAction action)
        {
            if (inputBufferTime <= 0f) return;
            bufferedAction = action;
            bufferedActionTimer = inputBufferTime;
        }

        void ClearInputBuffer() => bufferedAction = BufferedAction.None;

        void UpdateInputBuffer(float dt)
        {
            if (bufferedAction == BufferedAction.None) return;
            bufferedActionTimer -= dt;
            if (bufferedActionTimer < 0f)
            {
                ClearInputBuffer();
                return;
            }

            BufferedAction action = bufferedAction;
            bool done = action switch
            {
                BufferedAction.Punch => TryPunch(),
                BufferedAction.Dash => TryDash(),
                BufferedAction.Interact => TryInteract(),
                BufferedAction.UseItem => TryUseItem(),
                _ => true,
            };
            // Si el intento ha guardado otra acción en el buffer, esa se queda.
            if (done && bufferedAction == action) ClearInputBuffer();
        }

        // Aviso de «no tienes estamina»: vibración corta, sonido (si hay) y la barra parpadea (StaminaRefused).
        void NotifyStaminaRefused()
        {
            if (Time.time - lastStaminaRefusedTime < 0.3f) return;
            lastStaminaRefusedTime = Time.time;
            StaminaRefused?.Invoke();
            if (!IsLocalHuman) return;
            refusedSfx.Play2D();
            Racoon.Feedback.Vibration.Haptics.Play(this, Racoon.Feedback.Vibration.HapticPresets.StaminaRefused);
        }

        void OnInteractPressed()
        {
            if (!TryInteract()) BufferAction(BufferedAction.Interact);
        }

        bool TryInteract()
        {
            if (IsInAction || itemRecoveryRequired || chargingPunch || aimingItem || aimingTarget) return false;

            if (ventilation != null && ventilation.TryHandleInteract())
                return true;

            AssistInteract();
            StartAction(PlayerState.Interact, interactDuration * ActionTimeScale);
            interactRepeatTimer = interactRepeatInterval * ActionTimeScale;
            InteractRpc(InteractForward);
            return true;
        }

        void OnSwitchItemPressed()
        {
            // CanSwitch evita desequipar el único objeto que llevas.
            // Mientras apunta no cambia: la flecha es del objeto que tiene en la mano.
            if (IsInAction || itemRecoveryRequired || chargingPunch || aimingItem || aimingTarget || !inventory.CanSwitch ||
                inventory.IsRouletteSpinning) return;
            StartAction(PlayerState.SwitchItem, switchItemDuration);
            SwitchItemRpc();
        }

        void OnUsePressed()
        {
            if (!TryPunch()) BufferAction(BufferedAction.Punch);
        }

        bool TryPunch()
        {
            // Tirado por un objeto no se puede golpear ni lanzar hasta levantarse.
            if (IsInAction || itemRecoveryRequired || chargingPunch || aimingItem || State.IsGrounded()) return false;

            // Con un objeto en la ruleta, Usar solo la para (HUDController): no golpea ni lanza nada.
            if (inventory.IsRouletteSpinning) return true;

            // Usar = solo golpear (los objetos van por su propio botón). Un toque rápido es un puñetazo normal;
            // mantener carga el golpe (sin frenar). Si sale del buffer con el botón ya suelto, es un toque.
            if (punchCooldownTimer > 0f) return false;
            if (!HasStaminaFor(StaminaCost(punchStaminaCost)))
            {
                NotifyStaminaRefused();
                return true;
            }
            punchChargeTimer = 0f;
            chargingPunch = true;
            chargeReadyNotified = false;
            return true;
        }

        void OnUseItemPressed()
        {
            if (!TryUseItem()) BufferAction(BufferedAction.UseItem);
        }

        bool TryUseItem()
        {
            if (IsInAction || itemRecoveryRequired || chargingPunch || aimingItem || State.IsGrounded()) return false;

            // Algo se queda con la pulsación (invisible con el Antifas: robar).
            if (UseItemOverride != null && UseItemOverride()) return true;

            // Con un objeto en la ruleta, el botón solo la para (HUDController).
            if (inventory.IsRouletteSpinning || !inventory.HasEquipped) return true;

            // Ahora no se puede usar (otra bebida con la primera activa): no se apunta ni se gasta, se avisa.
            ItemData equipped = inventory.EquippedItem;
            if (equipped != null && !equipped.CanUse(this))
            {
                ItemUseRefused?.Invoke(equipped);
                return true;
            }

            // Se usa al soltar (UpdateItemAim): toque = autoapuntado, mantener = apuntar a mano.
            preAimDirection = StickAimDirection();
            aimingItem = true;
            aimingTarget = false;
            itemHoldTimer = 0f;
            return true;
        }

        void OnDashPressed()
        {
            if (!TryDash()) BufferAction(BufferedAction.Dash);
        }

        // El final del puñetazo (ya pasado su frame activo) se puede cancelar con un dash.
        bool CanDashCancelPunch => dashCancelsPunchRecovery && IsInAction && State == PlayerState.Punch && punchHitTimer < 0f;

        bool TryDash()
        {
            if (itemRecoveryRequired)
            {
                OnItemRecoveryMash();
                return true;
            }

            if (recoveryDashLockTimer > 0f)
            {
                recoveryDashLockTimer = recoveryDashLock;
                return true;
            }

            if (IsInAction && !CanDashCancelPunch) return false;

            bool bagFull = playerLoot != null && playerLoot.IsBagFull;
            // Con la bolsa llena: dash corto (o nada, si se desactiva), pero con aviso para que no parezca roto.
            if (bagFull && !allowDashWithFullBag)
            {
                if (IsLocalHuman) Racoon.Feedback.Vibration.Haptics.Play(this, Racoon.Feedback.Vibration.HapticPresets.BagFull, 0.7f);
                return true;
            }

            if (!infiniteDashActive)
            {
                if (dashCooldownTimer > 0f) return false;
                if (!HasStaminaFor(StaminaCost(dashStaminaCostFraction)))
                {
                    NotifyStaminaRefused();
                    return true;
                }
                SpendStamina(dashStaminaCostFraction * maxStamina);
            }

            if (chargingPunch) CancelPunchCharge();

            if (Camera.main != null)
                cameraTransform = Camera.main.transform;

            Vector2 move = MoveInput;
            Vector3 direction = move.sqrMagnitude > moveDeadzone * moveDeadzone
                ? GetCameraRelativeDirection(move)
                : Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;

            if (direction.sqrMagnitude < 0.0001f) direction = Vector3.forward;

            CancelRecoveryInvulnerability();
            dashDirection = direction;
            dashCooldownTimer = infiniteDashActive ? 0f : dashDuration + dashCooldown;
            StartAction(PlayerState.Dash, dashDuration);
            UpdateInvulnerability();
            DashRpc(direction);
            return true;
        }

        // ---------------- Dash ----------------

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Owner)]
        void DashRpc(Vector3 direction)
        {
            // El dueño lo oye en 2D; los demás, desde donde está el rival (más flojo cuanto más lejos).
            if (AudioManager.Instance != null)
            {
                if (IsLocalHuman) AudioManager.Instance.PlaySFX(SfxId.RacHeh);
                else AudioManager.Instance.PlaySFXAt(SfxId.RacHeh, transform.position, remoteActionVolume);
            }

            // El evento y los VFX se ejecutan para todos los clientes
            onDash?.Invoke(direction);
        }

        // ---------------- Interactuar ----------------

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Owner)]
        void InteractRpc(Vector3 forward)
        {
            // El sonido de interacción solo lo reproduce el jugador local
            if (IsOwner)
            {
                AudioManager.Instance.PlaySFX(SfxId.RacGrab);
            }

            onInteract?.Invoke(this);

            if (IsServer)
                ServerInteractWithNearest(false, forward);
        }

        /// <summary>
        /// Repite la interacción mientras el jugador mantiene pulsado Interact.
        /// Solo funciona con interactuables marcados como IRepeatableInteractable.
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void RepeatInteractRpc(Vector3 forward)
        {
            ServerInteractWithNearest(true, forward);
        }

        // Igual que el golpe: una esfera por delante del personaje (no se interactúa con lo que hay detrás).
        Vector3 InteractForward
        {
            get
            {
                // Con el autoapuntado activo cuenta hacia dónde va a mirar (el cuerpo puede estar aún girando).
                Vector3 direction = aimAssistTimer > 0f && aimAssistDirection.sqrMagnitude > 0.01f
                    ? aimAssistDirection
                    : Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
                return direction.sqrMagnitude < 0.0001f ? Vector3.forward : direction;
            }
        }

        // A la misma altura que la esfera del golpe (punchHeight), no por encima del personaje.
        Vector3 InteractCenter => InteractCenterFor(InteractForward);

        /// <summary>
        /// Hasta dónde llega la interacción desde el jugador (m, en el suelo): el borde de la esfera de interacción.
        /// Como el autoapuntado le gira hacia el objetivo, vale en cualquier dirección. Lo usan los avisos de «mantén».
        /// </summary>
        public float InteractReach => frontInteractRange + frontInteractRadius;

        /// <summary>Cada cuánto llega al servidor una interacción mantenida: dura interactDuration y no se repite
        /// antes de interactRepeatInterval. Los avisos de mantener (vender) cuadran su dial con esto.</summary>
        public float InteractRepeatCadence => Mathf.Max(interactRepeatInterval, interactDuration) * ActionTimeScale;

        /// <summary>
        /// Multiplicador del tiempo de saquear y de vender: 1 normalmente y menos con la bebida energética (más rápido).
        /// Válido en el dueño y en el servidor (los demás clientes no lo necesitan).
        /// </summary>
        public float ActionTimeScale => IsEnergyDrinkActive ? energyActionTimeScale : 1f;

        Vector3 InteractCenterFor(Vector3 forward) => transform.position + Vector3.up * punchHeight + forward * frontInteractRange;

        // «forward» es hacia donde miraba el dueño al pulsar: el autoapuntado le gira al instante y el giro puede
        // llegar al servidor después que el RPC.
        void ServerInteractWithNearest(bool repeatOnly, Vector3 forward)
        {
            forward = Vector3.ProjectOnPlane(forward, Vector3.up);
            forward = forward.sqrMagnitude < 0.0001f ? InteractForward : forward.normalized;
            Vector3 origin = transform.position + Vector3.up * punchHeight;

            int count = Physics.OverlapSphereNonAlloc(
                InteractCenterFor(forward),
                frontInteractRadius,
                overlapBuffer,
                interactMask,
                QueryTriggerInteraction.Collide
            );

            IInteractable best = null;
            float bestDistance = float.MaxValue;

            for (int i = 0; i < count; i++)
            {
                Collider hit = overlapBuffer[i];

                IInteractable interactable =
                    hit.GetComponentInParent<IInteractable>();

                // Al mantener E solo repetimos interactuables que
                // explícitamente permitan interacción continua.
                if (repeatOnly && interactable is not IRepeatableInteractable)
                    continue;

                if (interactable == null ||
                    !interactable.CanInteract(this))
                    continue;

                Vector3 closestPoint =
                    hit.ClosestPoint(origin);

                float distance =
                    (closestPoint - origin).sqrMagnitude;

                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = interactable;
                }
            }

            best?.Interact(this);
        }

        // ---------------- Rebote al chocar (solo dueño) ----------------

        // Corriendo (o en dash) contra algo: pequeño rebote hacia atrás en vez de pararse en seco.
        void TryCollisionBounce(Collision collision)
        {
            if (bounceStrength <= 0f || body.isKinematic || IsStunned || itemRecoveryRequired) return;
            if (Time.time - lastBounceTime < bounceCooldown || collision.contactCount == 0) return;

            // Normal media de los contactos que son pared (no suelo ni techo).
            Vector3 normal = Vector3.zero;
            for (int i = 0; i < collision.contactCount; i++)
            {
                Vector3 n = collision.GetContact(i).normal;
                if (Mathf.Abs(n.y) < 0.5f) normal += n;
            }
            normal = Vector3.ProjectOnPlane(normal, Vector3.up);
            if (normal.sqrMagnitude < 0.0001f) return;
            normal.Normalize();

            float impact = -Vector3.Dot(moveVelocity, normal);
            if (impact < bounceMinImpact) return;

            lastBounceTime = Time.time;
            Bumped?.Invoke();
            // Se quita lo que iba contra la pared y se devuelve una parte como rebote.
            Vector3 along = moveVelocity + normal * impact;
            moveVelocity = along * bounceKeepSpeed;
            knockbackVelocity += normal * (impact * bounceStrength);
        }

        // ---------------- Autoapuntado (solo dueño) ----------------

        // Hacia donde quiere ir: el stick si lo empuja; si no, hacia donde mira.
        Vector3 AssistReferenceDirection()
        {
            Vector2 move = MoveInput;
            Vector3 direction = move.sqrMagnitude > moveDeadzone * moveDeadzone
                ? GetCameraRelativeDirection(move)
                : Vector3.ProjectOnPlane(transform.forward, Vector3.up);
            return direction.sqrMagnitude < 0.0001f ? Vector3.forward : direction.normalized;
        }

        // Nota de 0 (mejor) en adelante, o -1 si queda fuera del alcance o del ángulo.
        static float AssistScore(Vector3 origin, Vector3 reference, Vector3 point, float range, float maxAngle)
        {
            Vector3 toTarget = Vector3.ProjectOnPlane(point - origin, Vector3.up);
            float distance = toTarget.magnitude;
            if (distance > range) return -1f;
            if (distance < 0.05f) return 0f;
            float angle = Vector3.Angle(reference, toTarget);
            if (angle > maxAngle) return -1f;
            // Pesa más la distancia, pero entre dos parecidos gana el que tiene delante.
            return distance / range + angle / 180f;
        }

        void FaceAssistTarget(Vector3 point, float holdTime)
        {
            Vector3 direction = Vector3.ProjectOnPlane(point - transform.position, Vector3.up);
            if (direction.sqrMagnitude < 0.0025f) return;
            aimAssistDirection = direction.normalized;
            aimAssistTimer = holdTime;
            // El cuerpo gira deprisa en FixedUpdate (AimAssistTurnRate). Solo si el giro es pequeño se pone ya, para
            // que no se note el escalón de un par de frames.
            Quaternion rotation = Quaternion.LookRotation(aimAssistDirection, Vector3.up);
            if (Quaternion.Angle(body.rotation, rotation) <= 25f)
            {
                body.rotation = rotation;
                transform.rotation = rotation;
            }
        }

        // Grados por segundo del giro del autoapuntado (media vuelta en ~0,12 s).
        const float AimAssistTurnRate = 1440f;

        /// <summary>
        /// Antes del frame activo del golpe o de la interacción: si el giro del autoapuntado aún no ha acabado, se
        /// completa ya para que el impacto salga hacia el objetivo.
        /// </summary>
        void CompleteAimAssistTurn()
        {
            if (aimAssistTimer <= 0f || aimAssistDirection.sqrMagnitude < 0.01f) return;
            Quaternion rotation = Quaternion.LookRotation(aimAssistDirection, Vector3.up);
            body.rotation = rotation;
            transform.rotation = rotation;
        }

        // Golpe: el rival más cercano por delante (o hacia donde empuja el stick).
        void AssistPunch()
        {
            if (punchAssistRange <= 0f) return;
            Vector3 origin = transform.position;
            Vector3 reference = AssistReferenceDirection();
            PlayerController best = null;
            float bestScore = float.MaxValue;

            int count = Physics.OverlapSphereNonAlloc(origin + Vector3.up * punchHeight, punchAssistRange, overlapBuffer,
                hitMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                PlayerController other = FindPlayerForHitCollider(overlapBuffer[i]);
                if (other == null || other == this || other == best || other.IsHiddenInVent) continue;
                float score = AssistScore(origin, reference, other.transform.position, punchAssistRange, punchAssistAngle);
                if (score < 0f || score >= bestScore) continue;
                bestScore = score;
                best = other;
            }

            if (best != null) FaceAssistTarget(best.transform.position, assistHoldTime);
        }

        // ¿Hay cerca algo que aceptar una interacción mantenida (estantería con loot, punto de venta con algo que vender)?
        // Sin esto, mantener Interact en vacío repetía la animación sin fin y dejaba al jugador al 30 % de velocidad.
        bool HasRepeatableTargetNearby()
        {
            float range = Mathf.Max(interactAssistRange, InteractReach);
            int count = Physics.OverlapSphereNonAlloc(transform.position + Vector3.up * punchHeight, range, overlapBuffer,
                interactMask, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                IInteractable interactable = overlapBuffer[i].GetComponentInParent<IInteractable>();
                if (interactable is not IRepeatableInteractable) continue;
                // CanInteract es del servidor: en el dueño solo se mira lo que se sabe aquí.
                if (interactable is LootPoint loot ? loot.LooksLootable : interactable.CanInteract(this)) return true;
            }
            return false;
        }

        // Recoger o vender: el interactuable útil más cercano (estantería con loot, punto de venta con algo que vender).
        void AssistInteract()
        {
            if (interactAssistRange <= 0f) return;
            Vector3 origin = transform.position;
            Vector3 reference = AssistReferenceDirection();
            Collider best = null;
            Vector3 bestPoint = origin;
            float bestScore = float.MaxValue;

            int count = Physics.OverlapSphereNonAlloc(origin + Vector3.up * punchHeight, interactAssistRange, overlapBuffer,
                interactMask, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                Collider hit = overlapBuffer[i];
                IInteractable interactable = hit.GetComponentInParent<IInteractable>();
                if (interactable == null) continue;
                // CanInteract es del servidor: en el dueño solo se mira lo que se sabe aquí.
                bool useful = interactable is LootPoint loot ? loot.LooksLootable : interactable.CanInteract(this);
                if (!useful) continue;
                // Hacia la estantería de verdad: entre su punto más cercano y su centro (si está dentro del
                // trigger, el punto más cercano es él mismo y no giraría nada).
                Vector3 closest = hit.ClosestPoint(origin);
                Vector3 point = Vector3.Lerp(closest, hit.bounds.center, interactAssistCenterBias);
                float score = AssistScore(origin, reference, point, interactAssistRange + hit.bounds.extents.magnitude,
                    interactAssistAngle);
                if (score < 0f || score >= bestScore) continue;
                bestScore = score;
                best = hit;
                bestPoint = point;
            }

            // Mientras dura el gesto de coger no le gira el stick.
            if (best != null) FaceAssistTarget(bestPoint, Mathf.Max(assistHoldTime, interactDuration));
        }

        public void SetVentilationLocked(bool locked)
        {
            if (!IsOwner)
                return;

            ventilationLocked = locked;

            // Al meterse en un conducto se pierde lo que estuviera preparando: la carga del puñetazo (que si no se
            // soltaba al salir) y el apuntado de objetos.
            if (locked)
            {
                CancelPunchCharge();
                punchHitTimer = -1f;
                aimingItem = false;
                aimingTarget = false;
                aimMagnetTarget = null;
                aimAssistTimer = 0f;
                ClearInputBuffer();
            }

            desiredVelocity = Vector3.zero;
            desiredDirection = Vector3.zero;
            moveVelocity = Vector3.zero;
            knockbackVelocity = Vector3.zero;

            if (body != null && !body.isKinematic)
                body.linearVelocity = Vector3.zero;
        }

        // ---------------- Inventario ----------------

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void SwitchItemRpc() => inventory.ServerTrySwitch();

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void UseItemRpc(bool dropBehind, bool hasTarget, Vector3 target)
        {
            // El dueño ya lo comprueba; esto es por si llega justo al acabar (no se gasta).
            ItemData equipped = inventory.EquippedItem;
            if (equipped != null && !equipped.CanUse(this))
            {
                ItemUseRefusedRpc(inventory.Database.GetId(equipped));
                return;
            }

            // Algunos se quedan en la mano al usarlos (el extintor, hasta vaciar el depósito).
            bool consumed = !(equipped != null && equipped.Effect != null && !equipped.Effect.ConsumesOnUse(this));
            ItemData item = consumed ? inventory.ServerConsumeEquipped() : equipped;
            if (item == null) return;
            if (consumed) ServerDiscardSpent(item);

            if (hasTarget) item.ServerUseAt(this, target);
            else item.ServerUse(this, dropBehind);
            ItemUsedRpc(inventory.Database.GetId(item));
        }

        // Uso continuo (extintor): un trozo más. Si vacía el depósito, el objeto se gasta (sin sonido de lanzar).
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void SprayItemRpc(Vector3 target)
        {
            ItemData equipped = inventory.EquippedItem;
            if (equipped == null || equipped.Effect == null || !equipped.Effect.ContinuousUse || !equipped.CanUse(this)) return;
            if (equipped.Effect.ServerSprayAt(this, equipped, target))
            {
                inventory.ServerConsumeEquipped();
                ServerDiscardSpent(equipped);
            }
        }

        // Objetos gastados que se quedan tirados (lata, extintor vacío): cada máquina suelta su copia visual.
        void ServerDiscardSpent(ItemData item)
        {
            if (item == null || !item.leaveOnFloorWhenSpent || item.heldVisualPrefab == null) return;
            Vector3 position = item.heldOnBody
                ? transform.TransformPoint(item.heldOffset)
                : transform.position + Vector3.up * 0.6f - transform.forward * 0.2f;
            Quaternion rotation = item.heldOnBody ? transform.rotation * Quaternion.Euler(item.heldEuler) : UnityEngine.Random.rotation;
            Vector3 toss = (-transform.forward * 1.2f + transform.right * UnityEngine.Random.Range(-1f, 1f) + Vector3.up * 2f);
            ItemDiscardedRpc(inventory.Database.GetId(item), position, rotation, toss);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void ItemDiscardedRpc(int itemId, Vector3 position, Quaternion rotation, Vector3 toss) =>
            Racoon.Items.DiscardedItem.Spawn(inventory.Database.Get(itemId), position, rotation, toss);

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void ItemUseRefusedRpc(int itemId) => ItemUseRefused?.Invoke(inventory.Database.Get(itemId));

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void ItemUsedRpc(int itemId)
        {
            ItemData item = inventory.Database.Get(itemId);
            if (item != null)
            {
                // El sonido del objeto equipado solo suena localmente para el dueño
                if (IsLocalHuman)
                {
                    item.useSfx.Play(transform.position);
                    AudioManager.Instance.PlaySFX(SfxId.ThrowItem);
                }
            }

            onItemUsed?.Invoke(item);
        }

        // ---------------- Golpe ----------------

        // El dueño detecta el impacto (se siente instantáneo) y el servidor lo valida.
        Vector3 PunchCenter => transform.position + Vector3.up * punchHeight + transform.forward * punchRange;

        void OwnerCheckPunchHit()
        {
            CompleteAimAssistTurn();
            lastPunchCheckTime = Time.time;
            lastPunchConnected = false;

            int count = Physics.OverlapSphereNonAlloc(
                PunchCenter, punchRadius, overlapBuffer,
                hitMask, QueryTriggerInteraction.Ignore);

            bool playerChecked = false, bananaKicked = false;
            bool dummyHit = false;
            PlayerController dodger = null;

            for (int i = 0; i < count; i++)
            {
                // Golpear al muñeco de entrenamiento (efecto visual local).
                TrainingDummy dummy = overlapBuffer[i].GetComponentInParent<TrainingDummy>();

                if (dummy != null)
                {
                    if (!dummyHit)
                    {
                        dummyHit = true;
                        lastPunchConnected = true;

                        // El puñetazo cargado provoca un tambaleo más fuerte.
                        dummy.Hit(transform.position, releasedPunchCharged);
                    }

                    continue;
                }

                // Un plátano en el suelo al alcance: sale volando (como mucho uno por golpe).
                if (!bananaKicked)
                {
                    BananaTrap banana = overlapBuffer[i].GetComponentInParent<BananaTrap>();
                    if (banana != null && banana.IsSpawned)
                    {
                        bananaKicked = true;
                        KickBananaRpc(banana.NetworkObject);
                        continue;
                    }
                }

                if (playerChecked) continue;
                PlayerController victim = FindPlayerForHitCollider(overlapBuffer[i]);
                if (victim == null || victim == this) continue;

                // Lo esquivó con un dash: no gastamos un RPC y seguimos mirando (antes, un rival invulnerable
                // delante «tapaba» al de al lado y el golpe no le daba a ninguno).
                if (victim.IsInvulnerable)
                {
                    dodger ??= victim;
                    continue;
                }
                playerChecked = true;
                lastPunchConnected = true;
                PunchHitRpc(victim.NetworkObject, releasedPunchCharged, releasedPunchLevel);
                // Hit confirm al instante en esta máquina (el del servidor llega una ida y vuelta después).
                PunchConnected?.Invoke(victim);
            }

            // Resultado del golpe (vibración): esquivado solo si no ha dado a nadie más.
            PunchOutcome outcome = playerChecked ? PunchOutcome.Hit
                : dodger != null ? PunchOutcome.Dodged
                : dummyHit ? PunchOutcome.Dummy
                : bananaKicked ? PunchOutcome.Banana
                : PunchOutcome.Whiff;
            PunchResolved?.Invoke(outcome);
            // Al que lo esquiva le llega a su máquina (su mando).
            if (outcome == PunchOutcome.Dodged && dodger.IsSpawned) dodger.PunchDodgedRpc();
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Everyone)]
        void PunchDodgedRpc()
        {
            // Esquiva perfecta (el puñetazo le pasa por encima durante el dash): premio de estamina, sonido y texto.
            if (perfectDodgeStaminaRefund > 0f && !exhausted)
            {
                stamina = Mathf.Min(maxStamina, stamina + perfectDodgeStaminaRefund * maxStamina);
                staminaNormalized.Value = stamina / maxStamina;
            }
            if (IsLocalHuman)
            {
                perfectDodgeSfx.Play2D();
                Racoon.VFX.WorldPopupText.Spawn(transform.position + Vector3.up * 2.3f,
                    Racoon.UI.Localization.Loc.T("hud.perfectdodge"), new Color(0.55f, 0.85f, 1f), 1f, 0.7f, 0.7f, transform);
            }
            DodgedPunch?.Invoke();
        }

        PlayerController FindPlayerForHitCollider(Collider candidate)
        {
            PlayerController victim = candidate.GetComponentInParent<PlayerController>();
            if (victim != null) return victim;
            // Hit Collider fuera de la jerarquía del jugador: registrado al spawnear.
            return hitColliderOwners.TryGetValue(candidate, out victim) && victim != null ? victim : null;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void KickBananaRpc(NetworkObjectReference bananaReference)
        {
            if (!bananaReference.TryGet(out NetworkObject bananaObject) ||
                !bananaObject.TryGetComponent(out BananaTrap banana))
                return;

            // Mismo margen que el golpe a un jugador.
            Vector3 toBanana = banana.transform.position - transform.position;
            toBanana.y = 0f;
            float maxDistance = punchRange + punchRadius + hitValidationTolerance;
            if (toBanana.magnitude > maxDistance) return;

            banana.ServerKick(Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized, this);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void PunchHitRpc(NetworkObjectReference victimReference, bool charged, byte level)
        {
            if (!victimReference.TryGet(out NetworkObject victimObject) ||
                !victimObject.TryGetComponent(out PlayerController victim) ||
                victim == this)
                return;

            // Dentro de un conducto no se golpea ni se recibe (el cliente podía mandarlo justo al entrar).
            if (IsHiddenInVent || victim.IsHiddenInVent) return;

            // No acepta golpes más rápidos que la animación (con margen por el jitter de red).
            if (Time.time - lastServerPunchTime < punchDuration * 0.75f) return;
            lastServerPunchTime = Time.time;

            Vector3 hitPoint = victim.hitCollider != null
                ? victim.hitCollider.ClosestPoint(transform.position)
                : victim.transform.position;
            Vector3 toVictim = hitPoint - transform.position;
            toVictim.y = 0f;
            float maxDistance = punchRange + punchRadius +
                (victim.hitCollider != null ? 0f : capsule != null ? capsule.radius * 2f : 1f) + hitValidationTolerance;
            if (toVictim.magnitude > maxDistance) return;

            Vector3 direction = toVictim.sqrMagnitude > 0.0001f ? toVictim.normalized : transform.forward;
            // Cargado: derriba como el 3º del combo (golpe fuerte), con su impacto naranja.
            bool level1 = !charged && level == 1;
            float knockback = punchKnockback * (charged ? chargedKnockbackMultiplier : level1 ? level1KnockbackMultiplier : 1f);
            victim.ServerApplyHit(direction * knockback, this, charged, level1 ? level1ComboHits : 1);
        }

        // ---------------- Efectos de objetos ----------------

        /// <summary>
        /// Solo servidor. Aturde temporalmente al jugador sin contar
        /// como un golpe del combo.
        /// </summary>
        /// <param name="slip">Resbalón (plátano): en vez de pararse en seco patina con su impulso y gira.</param>
        /// <param name="lootDropFraction">Parte del loot sin vender que se le cae, solo si el aturdimiento se aplica de
        /// verdad (lo confirma su dueño: si ya estaba tirado o inmune, no pierde nada).</param>
        /// <param name="dropDirection">Hacia dónde sale despedido lo que se le cae.</param>
        public void ServerApplyItemStun(float duration, bool slip = false, float lootDropFraction = 0f,
            Vector3 dropDirection = default)
        {
            if (!IsServer)
            {
                Debug.LogWarning("ServerApplyItemStun solo se puede llamar en el servidor.", this);
                return;
            }

            if (duration <= 0f) return;
            // Con el chile no le tumba nada (plátano, palomitas...). Tirado o recién levantado, tampoco.
            if (IsChiliActive || IsStunImmune) return;

            ItemStunRpc(duration, slip, Mathf.Clamp01(lootDropFraction), dropDirection);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void ConfirmItemStunDropRpc(float fraction, Vector3 direction)
        {
            if (fraction <= 0f || playerLoot == null || IsChiliActive) return;
            playerLoot.ServerDropLoot(direction, fraction);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void ItemStunRpc(float duration, bool slip, float lootDropFraction, Vector3 dropDirection)
        {
            // El servidor ya lo mira (IsStunImmune), pero su copia llega con retraso: aquí manda el valor al día.
            if (itemRecoveryRequired || stunImmunityTimer > 0f) return;

            // El aturdimiento se aplica: ahora sí se le cae parte de la bolsa (antes se soltaba aunque no cayera).
            if (lootDropFraction > 0f) ConfirmItemStunDropRpc(lootDropFraction, dropDirection);

            if (slip && AudioManager.Instance != null)
            {
                // Sonido de dizzy al quedarse tirado por el plátano: en su canal, para cortarlo al levantarse.
                AudioManager.Instance.PlayChannel(dizzySfxChannel, SfxId.Dizzy);
            }
            // Cancela cualquier golpe que estuviera preparando.
            punchHitTimer = -1f;

            // Resbalón: la velocidad la conoce bien el dueño (el servidor la ve con retraso).
            Vector3 slide = Vector3.zero;
            if (slip)
            {
                Vector3 velocity = body.isKinematic ? Vector3.zero : body.linearVelocity;
                velocity.y = 0f;
                slide = velocity * slipMomentumMultiplier;

                if (slide.magnitude < slipMinSpeed)
                {
                    Vector3 direction = slide.sqrMagnitude > 0.01f
                        ? slide.normalized
                        : Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
                    slide = direction * slipMinSpeed;
                }
            }

            // Detenemos el movimiento controlado; si resbala, el impulso sigue como knockback (patina).
            moveVelocity = Vector3.zero;
            desiredVelocity = Vector3.zero;
            desiredDirection = Vector3.zero;
            knockbackVelocity = slide;
            slipTimer = slip ? slipDuration : 0f;
            aimingItem = false;

            if (!body.isKinematic)
            {
                Vector3 velocity = body.linearVelocity;
                body.linearVelocity = new Vector3(slide.x, velocity.y, slide.z);
            }

            // No cuenta para el combo de puñetazos.
            stunInvulnerable = false;
            recoveryInvulnerabilityTimer = 0f;
            pendingRecoveryInvulnerability = 0f;

            CancelPunchCharge();
            itemRecoveryProgress = 0f;
            itemRecoveryRequired = true;

            // Downed se mantiene hasta levantarse (FinishItemRecovery vuelve a Idle), no solo lo que dura el stun.
            StartAction(PlayerState.Downed, duration);
            ItemRecoveryStarted?.Invoke();
            ItemStunned?.Invoke(slip);
        }

        /// <summary>
        /// Solo servidor. Bebida energética: durante <paramref name="duration"/> segundos la estamina es infinita
        /// (correr, dash y puñetazos no gastan) y el dash no tiene cooldown. No se puede tomar otra mientras dura
        /// (EnergyDrinkEffect.CanUse); si aun así llega, se renueva.
        /// </summary>
        public void ServerApplyEnergyDrink(float duration)
        {
            if (!IsServer)
            {
                Debug.LogWarning("ServerApplyEnergyDrink solo se puede llamar en el servidor.", this);
                return;
            }

            if (duration <= 0f) return;

            serverEnergyEndTime = Mathf.Max(serverEnergyEndTime, Time.time + duration);
            EnergyDrinkRpc(duration);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void EnergyDrinkRpc(float duration)
        {
            if (IsLocalHuman)
            {
                AudioManager.Instance.PlaySFX(SfxId.SodaCan);
            }

            infiniteDashActive = true;
            energyDrinkVisible.Value = true;
            infiniteDashTimer = Mathf.Max(infiniteDashTimer, duration);
            infiniteDashDuration = Mathf.Max(infiniteDashTimer, 0.01f);
            energyDrinkEndTime.Value = Racoon.GameClock.Now + infiniteDashTimer;
            dashCooldownTimer = 0f;
        }

        /// <summary>
        /// Solo servidor. Chile: invulnerable durante <paramref name="duration"/> segundos (puñetazos, objetos que
        /// tumban, tomates y nubes de hongo no le afectan).
        /// </summary>
        public void ServerApplyChili(float duration)
        {
            if (!IsServer || duration <= 0f) return;
            chiliEndTime.Value = System.Math.Max(chiliEndTime.Value, Racoon.GameClock.Now + duration);
            controlsInvertedEndTime.Value = 0;
            ChiliRpc(duration);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void ChiliRpc(float duration)
        {
            chiliTimer = Mathf.Max(chiliTimer, duration);
            invertedTimer = 0f; // El chile también quita el mareo del hongo.
            UpdateInvulnerability();
        }

        /// <summary>
        /// Solo servidor. Hongo: controles de movimiento invertidos durante <paramref name="duration"/> segundos
        /// (se renueva si ya los tenía). Con el chile no le afecta.
        /// </summary>
        public void ServerApplyInvertControls(float duration)
        {
            if (!IsServer || duration <= 0f || IsChiliActive) return;
            controlsInvertedEndTime.Value = System.Math.Max(controlsInvertedEndTime.Value, Racoon.GameClock.Now + duration);
            InvertControlsRpc(duration);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void InvertControlsRpc(float duration) => invertedTimer = Mathf.Max(invertedTimer, duration);

        /// <summary>
        /// Solo servidor. Golpe flojo de objeto (tomate): un empujón y un tambaleo corto (HitStun), sin tumbarlo, sin
        /// machacar botones, sin contar para el combo y sin soltar loot. Lo esquivan los i-frames y el chile.
        /// </summary>
        public void ServerApplyItemKnock(Vector3 push, float stunDuration)
        {
            if (!IsServer || IsChiliActive || IsInvulnerable) return;
            ItemKnockRpc(push, stunDuration);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void ItemKnockRpc(Vector3 push, float stunDuration)
        {
            if (IsInvulnerable || itemRecoveryRequired) return;

            knockbackVelocity = push;
            moveVelocity = Vector3.zero;
            punchHitTimer = -1f;
            CancelPunchCharge();
            aimingItem = false;

            // Mira hacia de donde venía (la animación de golpe asume impacto frontal).
            Vector3 facing = -push;
            facing.y = 0f;
            if (facing.sqrMagnitude > 0.0001f)
            {
                Quaternion rotation = Quaternion.LookRotation(facing.normalized, Vector3.up);
                if (body.isKinematic) transform.rotation = rotation;
                else body.rotation = rotation;
            }

            if (stunDuration > 0f)
            {
                stunInvulnerable = false;
                pendingRecoveryInvulnerability = 0f;
                StartAction(PlayerState.HitStun, stunDuration);
            }
        }

        // ---------------- Recibir golpe ----------------

        /// <summary>
        /// Solo servidor. Punto de entrada para CUALQUIER cosa que golpee al jugador (puñetazo,
        /// objetos lanzados...). Se ignora si está en invincibility-frames.
        /// <paramref name="charged"/>: puñetazo cargado; derriba aunque no toque por combo y su impacto sale naranja.
        /// </summary>
        public void ServerApplyHit(Vector3 knockback, PlayerController attacker = null, bool charged = false, int comboWeight = 1)
        {
            if (!IsServer)
            {
                Debug.LogWarning("ServerApplyHit solo se puede llamar en el servidor.", this);
                return;
            }
            if (IsInvulnerable) return;

            ReceiveHitRpc(knockback, attacker != null ? attacker.NetworkObjectId : ulong.MaxValue, charged,
                (byte)Mathf.Clamp(comboWeight, 1, 3));
        }

        // El golpe lo resuelve el dueño de la víctima: tiene la información más reciente de sus
        // i-frames (el valor que ve el servidor llega con latencia), así el dash se siente justo.
        // También lleva la cuenta del combo, así nunca se desincroniza con lo que ve el jugador.
        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void ReceiveHitRpc(Vector3 knockback, ulong attackerObjectId, bool charged, byte comboWeight)
        {
            if (IsInvulnerable) return;

            // Combo: vuelve a 0 si ha pasado demasiado desde el último golpe.
            if (Time.time - lastHitTime > comboResetTime) comboHits = 0;
            lastHitTime = Time.time;
            comboHits += Mathf.Max(1, comboWeight);
            int hitNumber = Mathf.Min(comboHits, hitsForHeavy);
            bool heavy = charged || comboHits >= hitsForHeavy;
            if (heavy) comboHits = 0;
            HitReaction reaction = heavy ? heavyHit : lightHit;

            // Solo el dueño mueve su personaje, así que es él quien aplica el empujón.
            // Se sustituye (no se suma) para que varios golpes seguidos no lo lancen cada vez más lejos.
            knockbackVelocity = knockback * reaction.knockbackMultiplier;
            moveVelocity = Vector3.zero;
            if (reaction.upwardVelocity > 0f && !body.isKinematic)
            {
                Vector3 velocity = body.linearVelocity;
                body.linearVelocity = new Vector3(velocity.x, Mathf.Max(velocity.y, reaction.upwardVelocity), velocity.z);
            }

            // Mira hacia quien le ha golpeado (las animaciones de golpe asumen impacto frontal).
            Vector3 facing = -knockback;
            facing.y = 0f;
            if (facing.sqrMagnitude > 0.0001f)
            {
                Quaternion rotation = Quaternion.LookRotation(facing.normalized, Vector3.up);
                if (body.isKinematic) transform.rotation = rotation;
                else body.rotation = rotation;
            }

            punchHitTimer = -1f; // Un golpe recibido cancela el tuyo...
            CancelPunchCharge(); // ...y la carga.
            stunInvulnerable = reaction.invulnerableWhileStunned;
            recoveryInvulnerabilityTimer = 0f;
            pendingRecoveryInvulnerability = reaction.recoveryInvulnerability;
            StartAction(heavy ? PlayerState.Knockdown : PlayerState.HitStun, reaction.stunDuration);
            UpdateInvulnerability(); // El derribo es invulnerable desde este mismo frame.
            HitReactedRpc(attackerObjectId, (byte)hitNumber, heavy, charged);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Owner)]
        void HitReactedRpc(ulong attackerObjectId, byte hitNumber, bool heavy, bool charged)
        {
            if (IsLocalHuman)
            {
                if (heavy)
                {
                    AudioManager.Instance.PlaySFX(SfxId.Dizzy);

                }
            }
            PlayerController attacker = null;
            if (NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(attackerObjectId, out NetworkObject attackerObject))
                attackerObject.TryGetComponent(out attacker);

            debugComboHits = hitNumber;
            debugLastHitTime = Time.time;
            // Antes de los eventos: PlayerVFX lo lee para pintar el impacto naranja.
            LastHitWasCharged = charged;

            // El golpe fuerte le hace soltar parte del loot que no ha vendido (lo decide el servidor).
            // Un golpe interrumpe la venta: el tiempo manteniendo en la caja vuelve a cero.
            if (IsServer) SellPoint.ServerResetHoldFor(this);

            if (heavy && IsServer && playerLoot != null)
            {
                Vector3 away = attacker != null ? transform.position - attacker.transform.position : -transform.forward;
                playerLoot.ServerDropLoot(away);
            }

            onHitReceived?.Invoke(attacker);
            if (heavy)
            {
                onHeavyHit?.Invoke(attacker);
            }
            else
            {
                onLightHit?.Invoke(attacker, hitNumber);
            }

        }

        // Rangos configurados (con el objeto seleccionado, también fuera de Play).
        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0f, 1f, 1f, 0.35f);
            Gizmos.DrawWireSphere(InteractCenter, frontInteractRadius);
            Gizmos.color = new Color(1f, 0f, 0f, 0.35f);
            Gizmos.DrawWireSphere(PunchCenter, punchRadius);
        }

        // En Play, lo que está pasando ahora mismo. Funciona en todos los clientes porque usa el
        // estado replicado (la comprobación real del golpe solo se ve en el dueño del que golpea).
        // En la Game view hay que activar el botón "Gizmos".
        void OnDrawGizmos()
        {
            if (!drawRuntimeGizmos || !Application.isPlaying || !IsSpawned) return;

            if (State == PlayerState.Interact)
            {
                Gizmos.color = Color.cyan;
                Gizmos.DrawWireSphere(InteractCenter, frontInteractRadius);
            }

            if (State == PlayerState.Punch || IsChargingPunch)
            {
                Gizmos.color = IsChargingPunch || IsChargedPunch ? new Color(1f, 0.3f, 0f) : new Color(1f, 0.5f, 0f);
                Gizmos.DrawWireSphere(PunchCenter, punchRadius);
            }

            // Frame activo: rojo si ha encontrado a alguien, amarillo si ha fallado.
            if (Time.time - lastPunchCheckTime < punchGizmoTime)
            {
                Gizmos.color = lastPunchConnected ? new Color(1f, 0f, 0f, 0.5f) : new Color(1f, 1f, 0f, 0.35f);
                Gizmos.DrawSphere(PunchCenter, punchRadius);
            }

            if (IsInvulnerable)
            {
                // Burbuja azul que envuelve la cápsula mientras duran los i-frames.
                Vector3 center = capsule != null ? transform.TransformPoint(capsule.center) : transform.position;
                float radius = capsule != null ? Mathf.Max(capsule.radius, capsule.height * 0.5f) + 0.1f : 0.8f;
                Gizmos.color = new Color(0.3f, 0.6f, 1f, 0.3f);
                Gizmos.DrawSphere(center, radius);
                Gizmos.color = new Color(0.3f, 0.6f, 1f);
                Gizmos.DrawWireSphere(center, radius);
            }

#if UNITY_EDITOR
            // Contador del combo recibido sobre la cabeza mientras sigue vivo.
            if (Time.time - debugLastHitTime < comboResetTime)
            {
                bool heavy = debugComboHits >= hitsForHeavy;
                var style = new GUIStyle(UnityEditor.EditorStyles.boldLabel);
                style.normal.textColor = heavy ? Color.red : Color.yellow;
                UnityEditor.Handles.Label(transform.position + Vector3.up * 2f,
                    heavy ? "¡DERRIBO!" : $"Golpes {debugComboHits}/{hitsForHeavy}", style);
            }
#endif
        }
    }
}