namespace Racoon.Feedback.Vibration
{
    /// <summary>
    /// Biblioteca de efectos. TODAS las acciones del juego se sienten, y cada una con su firma propia:
    ///  1. Nivel: lo que se repite mucho (pasos, coger, tics, menús, dash...) va más BAJO (.Gain &lt; 1), para que no canse y
    ///     lo importante (impactos, derribos, explosiones, ventas) destaque por contraste.
    ///  2. Motor: agudo/derecha = clics, tintineos, roces · grave/izquierda = peso, golpes sordos · los dos = impacto.
    ///  3. Ataque: seco (golpes) · creciente (dash, arrancar) · blando (latido).
    ///  4. Ritmo: un toque · doble (confirmar, "no") · rebotes que decaen (caídas) · redoble (dinero).
    ///  5. Gatillos (DualSense, <see cref="TriggerPulse"/>): los impactos también se notan en los dedos que reposan
    ///     sobre L2/R2 (vibración grave = golpe, aguda = zumbido, "máquina" = mecanismo, "galope" = ritmo).
    ///     En Xbox, DualShock 4 y Switch se replican con un toque extra de motor.
    /// Las frecuencias (lowHz/highHz) solo las usa el HD Rumble del Pro Controller de Switch.
    /// </summary>
    public static class HapticPresets
    {
        static HapticEnvelope E(float low, float high, float attack, float hold, float release,
            float power = 1.6f, float delay = 0f, float pulseHz = 0f, float duty = 0.5f, float jitter = 0f,
            float lowHz = 0f, float highHz = 0f) =>
            new(low, high, attack, hold, release, power, delay, pulseHz, duty, jitter, lowHz, highHz);

        const TriggerTarget L = TriggerTarget.Left;
        const TriggerTarget R = TriggerTarget.Right;
        const TriggerTarget B = TriggerTarget.Both;

        static TriggerPulse T(TriggerTarget target, TriggerEffect effect, float duration, float delay = 0f, float fallback = -1f) =>
            new(target, effect, duration, delay, fallback);

        // Golpe en el dedo: vibración grave del gatillo (amplitud 1-8).
        static TriggerEffect Kick(int amplitude) => TriggerEffect.Vibration(0, amplitude, 28);
        // Zumbido fino del gatillo.
        static TriggerEffect Buzz(int amplitude, int hz = 160) => TriggerEffect.Vibration(0, amplitude, hz);

        // ================= Locomoción =================

        /// <summary>Pisada corriendo (ligero, agudo, seca) + un toque en el R2 que estás apretando.</summary>
        public static readonly HapticCue StepRun = new HapticCue("StepRun",
            E(0.10f, 0.30f, 0.001f, 0.025f, 0.035f, 2.4f, lowHz: 110f, highHz: 260f))
            .With(T(R, Kick(1), 0.03f, fallback: 0f)).Gain(0.55f);

        /// <summary>Pisada andando (ligero, más suave).</summary>
        public static readonly HapticCue StepWalk = new HapticCue("StepWalk",
            E(0.06f, 0.20f, 0.001f, 0.02f, 0.03f, 2.4f, highHz: 220f)).Gain(0.55f);

        /// <summary>Peso de la bolsa en cada pisada (grave, blando): se suma a la pisada cuando vas cargado.</summary>
        public static readonly HapticCue StepWeight = new HapticCue("StepWeight",
            E(0.45f, 0.05f, 0.008f, 0.035f, 0.08f, 1.5f, lowHz: 65f))
            .With(T(L, Kick(2), 0.05f, fallback: 0f)).Gain(0.65f);

        /// <summary>Arrancar a correr (medio, creciente): el primer empujón, y el R2 "agarra".</summary>
        public static readonly HapticCue RunStart = new HapticCue("RunStart",
            E(0.40f, 0.30f, 0.05f, 0.03f, 0.10f, 2f, lowHz: 90f, highHz: 260f))
            .With(T(R, TriggerEffect.Vibration(0, 3, 40), 0.10f)).Gain(0.55f);

        /// <summary>Derrape (medio): roce áspero que se nota también rascando en el R2, y un "tum" al clavarse.</summary>
        public static readonly HapticCue Skid = new HapticCue("Skid",
            E(0.10f, 0.45f, 0.01f, 0.10f, 0.08f, 1.2f, jitter: 0.8f, highHz: 480f),
            E(0.45f, 0.05f, 0.001f, 0.04f, 0.08f, 2.4f, delay: 0.12f, lowHz: 70f))
            .With(T(R, TriggerEffect.Machine(0, 9, 6, 2, 45, 1), 0.18f)).Gain(0.7f);

        /// <summary>Dash, arranque: bocanada ligera de viento (aguda, áspera, sube y se corta). El golpe va al aterrizar.</summary>
        public static readonly HapticCue Dash = new HapticCue("Dash",
            E(0.05f, 0.40f, 0.05f, 0.05f, 0.08f, 1.4f, jitter: 0.7f, highHz: 420f))
            .With(T(R, TriggerEffect.Vibration(0, 2, 140), 0.12f, fallback: 0f)).Gain(0.7f);

        /// <summary>Dash, aterrizaje: "tum" de pies contra el suelo (grave, seco) y un rebote pequeño.</summary>
        public static readonly HapticCue DashLand = new HapticCue("DashLand",
            E(0.70f, 0.25f, 0.001f, 0.05f, 0.09f, 2.4f, lowHz: 70f, highHz: 220f),
            E(0.25f, 0.05f, 0.001f, 0.03f, 0.06f, 2.4f, delay: 0.09f, lowHz: 60f))
            .With(T(B, Kick(4), 0.06f)).Gain(0.6f);

        /// <summary>Rebote contra pared (fuerte, grave, seco): "TUM" que te frena en seco, en los dos gatillos.</summary>
        public static readonly HapticCue Bump = new HapticCue("Bump",
            E(0.85f, 0.35f, 0.001f, 0.06f, 0.12f, 2.4f, lowHz: 70f, highHz: 220f))
            .With(T(B, Kick(8), 0.07f));

        /// <summary>
        /// Resbalón con el plátano: BARRIDO de un lado a otro del mando (de derecha a izquierda, como los pies que se
        /// van), culetazo fuerte y un rebote. En los gatillos el barrido va de R2 a L2. El R2 se suelta (PlayerHaptics).
        /// </summary>
        public static readonly HapticCue Slip = new HapticCue("Slip",
            E(0f, 0.75f, 0.01f, 0.06f, 0.05f, 1.6f, jitter: 0.4f, highHz: 520f),
            E(0.30f, 0.45f, 0.01f, 0.06f, 0.05f, 1.6f, delay: 0.08f, jitter: 0.4f, lowHz: 120f, highHz: 380f),
            E(0.75f, 0f, 0.01f, 0.06f, 0.06f, 1.6f, delay: 0.16f, jitter: 0.4f, lowHz: 90f),
            E(1f, 0.45f, 0.001f, 0.07f, 0.18f, 2.2f, delay: 0.30f, lowHz: 65f),
            E(0.50f, 0.05f, 0.001f, 0.05f, 0.12f, 2.4f, delay: 0.56f, lowHz: 60f))
            .With(T(R, TriggerEffect.Vibration(0, 7, 120), 0.10f), T(L, TriggerEffect.Vibration(0, 7, 120), 0.10f, 0.12f),
                  T(B, Kick(8), 0.08f, 0.30f), T(L, Kick(5), 0.06f, 0.56f));

        /// <summary>Levantarse (medio, creciente, grave): empujar el suelo.</summary>
        public static readonly HapticCue GetUp = new HapticCue("GetUp",
            E(0.45f, 0.20f, 0.10f, 0.04f, 0.08f, 2f, lowHz: 100f, highHz: 260f))
            .With(T(B, TriggerEffect.Vibration(0, 3, 50), 0.12f));

        // ================= Combate =================

        /// <summary>Puñetazo al aire: latigazo con cuerpo (se nota siempre, conecte o no).</summary>
        public static readonly HapticCue PunchSwing = new HapticCue("PunchSwing",
            E(0.30f, 0.70f, 0.004f, 0.04f, 0.06f, 2.2f, lowHz: 120f, highHz: 320f))
            .With(T(R, Buzz(3, 120), 0.05f)).Gain(0.6f);

        /// <summary>Empiezas a cargar el golpe: el puño se cierra (toque grave que "agarra").</summary>
        public static readonly HapticCue ChargeStart = new HapticCue("ChargeStart",
            E(0.55f, 0.20f, 0.01f, 0.05f, 0.06f, 2f, lowHz: 90f, highHz: 260f))
            .With(T(B, Kick(2), 0.05f)).Gain(0.6f);

        /// <summary>Soltar el cargado (fuerte, seco, los dos): toda la tensión de golpe.</summary>
        public static readonly HapticCue PunchChargedRelease = new HapticCue("PunchChargedRelease",
            E(0.85f, 0.65f, 0.001f, 0.06f, 0.14f, 2.4f, lowHz: 90f, highHz: 260f))
            .With(T(B, Kick(7), 0.08f));

        /// <summary>Carga completa: doble clic nítido, también en los gatillos.</summary>
        public static readonly HapticCue ChargeReady = new HapticCue("ChargeReady",
            E(0.30f, 0.70f, 0.001f, 0.035f, 0.03f, 2.4f, highHz: 600f),
            E(0.30f, 0.70f, 0.001f, 0.035f, 0.05f, 2.4f, delay: 0.10f, highHz: 700f))
            .With(T(B, Buzz(7, 200), 0.04f), T(B, Buzz(7, 200), 0.04f, 0.10f));

        /// <summary>Tu golpe CONECTA (fuerte): crack seco, hueco y cuerpo grave; golpe en los dos gatillos.</summary>
        public static readonly HapticCue HitConfirm = new HapticCue("HitConfirm",
            E(1f, 1f, 0.001f, 0.07f, 0.09f, 2.2f, lowHz: 110f, highHz: 320f),
            E(0.65f, 0.15f, 0.004f, 0.05f, 0.12f, 2f, delay: 0.10f, lowHz: 70f))
            .With(T(B, Kick(8), 0.09f));

        /// <summary>Tu golpe cargado/derriba (máximo): crack, hueco más largo y retumbe gordo.</summary>
        public static readonly HapticCue HitConfirmHeavy = new HapticCue("HitConfirmHeavy",
            E(1f, 1f, 0.001f, 0.08f, 0.14f, 2f, lowHz: 90f, highHz: 300f),
            E(0.80f, 0.20f, 0.004f, 0.06f, 0.28f, 1.6f, delay: 0.14f, lowHz: 60f))
            .With(T(B, Kick(8), 0.10f), T(B, TriggerEffect.Machine(0, 9, 7, 3, 30, 1), 0.20f, 0.14f));

        /// <summary>El rival que derribas cae al suelo: golpe sordo y grave.</summary>
        public static readonly HapticCue KnockdownThud = new HapticCue("KnockdownThud",
            E(0.80f, 0.15f, 0.003f, 0.06f, 0.20f, 1.8f, delay: 0.04f, lowHz: 60f))
            .With(T(L, Kick(7), 0.08f, 0.04f));

        /// <summary>Recibes un golpe (fuerte, seco; con dirección) y el cuerpo encaja.</summary>
        public static readonly HapticCue HitLight = new HapticCue("HitLight",
            E(1f, 0.70f, 0.001f, 0.07f, 0.10f, 2.2f, lowHz: 100f, highHz: 260f),
            E(0.45f, 0.05f, 0.004f, 0.04f, 0.10f, 2f, delay: 0.10f, lowHz: 65f))
            .With(T(B, Kick(8), 0.08f));

        /// <summary>Recibes el derribo (máximo): impacto, vuelo y rebotes contra el suelo que decaen.</summary>
        public static readonly HapticCue HitHeavy = new HapticCue("HitHeavy",
            E(1f, 0.9f, 0.001f, 0.09f, 0.14f, 2f, lowHz: 85f, highHz: 240f),
            E(0.90f, 0.25f, 0.001f, 0.06f, 0.14f, 2.4f, delay: 0.40f, lowHz: 60f),
            E(0.55f, 0.05f, 0.001f, 0.05f, 0.12f, 2.4f, delay: 0.62f, lowHz: 55f))
            .With(T(B, Kick(8), 0.10f), T(B, Kick(7), 0.07f, 0.40f), T(B, Kick(4), 0.06f, 0.62f));

        /// <summary>Cada pulsación para levantarte (crece con el progreso desde PlayerHaptics).</summary>
        public static readonly HapticCue RecoveryMash = new HapticCue("RecoveryMash",
            E(0.20f, 0.40f, 0.002f, 0.025f, 0.04f, 2.2f, highHz: 300f))
            .With(T(B, Buzz(3, 120), 0.03f, fallback: 0f)).Gain(0.65f);

        /// <summary>Te levantas tras machacar (medio-fuerte, creciente).</summary>
        public static readonly HapticCue RecoveryDone = new HapticCue("RecoveryDone",
            E(0.65f, 0.55f, 0.02f, 0.06f, 0.12f, 2f, lowHz: 110f, highHz: 320f))
            .With(T(B, TriggerEffect.Vibration(0, 6, 60), 0.12f));

        /// <summary>Tu puñetazo atraviesa a alguien que lo esquiva: "fuuu" hueco, sin impacto.</summary>
        public static readonly HapticCue PunchDodged = new("PunchDodged",
            E(0.05f, 0.40f, 0.03f, 0.04f, 0.10f, 1.6f, jitter: 0.5f, highHz: 260f));

        /// <summary>Esquivas un golpe: dos destellos rápidos que suben.</summary>
        public static readonly HapticCue PerfectDodge = new HapticCue("PerfectDodge",
            E(0.05f, 0.55f, 0.001f, 0.025f, 0.03f, 2.5f, highHz: 700f),
            E(0.10f, 0.65f, 0.001f, 0.025f, 0.05f, 2.5f, delay: 0.08f, highHz: 900f))
            .With(T(B, Buzz(5, 220), 0.03f), T(B, Buzz(6, 240), 0.03f, 0.08f));

        /// <summary>Golpeas un plátano: "clac" de cáscara.</summary>
        public static readonly HapticCue BananaKick = new HapticCue("BananaKick",
            E(0.40f, 0.70f, 0.001f, 0.045f, 0.06f, 2.4f, lowHz: 140f, highHz: 520f))
            .With(T(R, Kick(5), 0.05f));

        // ================= Objetos =================

        /// <summary>Usar objeto (medio, los dos, corto).</summary>
        public static readonly HapticCue UseItem = new HapticCue("UseItem",
            E(0.50f, 0.60f, 0.001f, 0.05f, 0.08f, 2.2f, lowHz: 140f, highHz: 300f))
            .With(T(R, Kick(5), 0.05f));

        /// <summary>Cambiar de objeto: clic-clac mecánico.</summary>
        public static readonly HapticCue SwitchItem = new HapticCue("SwitchItem",
            E(0.10f, 0.45f, 0.001f, 0.02f, 0.02f, 2.5f, highHz: 520f),
            E(0.10f, 0.35f, 0.001f, 0.02f, 0.03f, 2.5f, delay: 0.06f, highHz: 420f))
            .With(T(R, Buzz(3, 220), 0.025f), T(R, Buzz(2, 200), 0.025f, 0.06f)).Gain(0.65f);

        /// <summary>No se puede: bzz-bzz grave de "error".</summary>
        public static readonly HapticCue Refused = new HapticCue("Refused",
            E(0.50f, 0.15f, 0.002f, 0.07f, 0.03f, 1.6f, lowHz: 60f),
            E(0.50f, 0.15f, 0.002f, 0.07f, 0.04f, 1.6f, delay: 0.15f, lowHz: 60f))
            .With(T(B, TriggerEffect.Vibration(0, 4, 25), 0.07f), T(B, TriggerEffect.Vibration(0, 4, 25), 0.07f, 0.15f));

        /// <summary>Lanzar algo con fuerza (plátano): latigazo.</summary>
        public static readonly HapticCue ThrowWhip = new HapticCue("ThrowWhip",
            E(0.35f, 0.65f, 0.005f, 0.05f, 0.07f, 2.2f, highHz: 420f))
            .With(T(R, Buzz(5, 140), 0.06f));

        /// <summary>Lanzar algo blando (tomate, seta): empujón.</summary>
        public static readonly HapticCue ThrowSoft = new HapticCue("ThrowSoft",
            E(0.55f, 0.40f, 0.008f, 0.05f, 0.08f, 2f, lowHz: 100f, highHz: 260f))
            .With(T(R, Kick(4), 0.06f));

        /// <summary>Tu tomate acierta: "plof" que confirma.</summary>
        public static readonly HapticCue TomatoConfirm = new HapticCue("TomatoConfirm",
            E(0.60f, 0.60f, 0.001f, 0.05f, 0.09f, 2.2f, lowHz: 90f, highHz: 300f))
            .With(T(R, Kick(6), 0.06f));

        /// <summary>Te dan con un tomate (fuerte, blando, húmedo): golpe pastoso y gotas.</summary>
        public static readonly HapticCue TomatoSplat = new HapticCue("TomatoSplat",
            E(0.85f, 0.40f, 0.004f, 0.07f, 0.14f, 1.8f, lowHz: 70f, highHz: 200f),
            E(0.05f, 0.30f, 0.001f, 0.02f, 0.03f, 2.4f, delay: 0.16f, highHz: 500f),
            E(0.05f, 0.25f, 0.001f, 0.02f, 0.03f, 2.4f, delay: 0.25f, highHz: 560f))
            .With(T(B, Kick(6), 0.08f));

        /// <summary>Hongo que aterriza: "puff" HUMEANTE (sube blando, se queda flotando con ruido y se disipa).</summary>
        public static readonly HapticCue MushroomPuff = new HapticCue("MushroomPuff",
            E(0.60f, 0.20f, 0.02f, 0.04f, 0.10f, 1.8f, lowHz: 60f, highHz: 200f),
            E(0.30f, 0.35f, 0.10f, 0.35f, 0.45f, 0.8f, delay: 0.04f, jitter: 0.85f, lowHz: 55f, highHz: 260f))
            .With(T(B, TriggerEffect.VibrationZones(35, 5, 5, 4, 4, 4, 3, 3, 2, 2, 1), 0.6f));

        /// <summary>Te invierten los controles: mareo que va de un lado a otro (de L2 a R2).</summary>
        public static readonly HapticCue InvertedStart = new HapticCue("InvertedStart",
            E(0.65f, 0f, 0.01f, 0.07f, 0.08f, 1.6f, lowHz: 60f),
            E(0f, 0.65f, 0.01f, 0.07f, 0.10f, 1.6f, delay: 0.16f, highHz: 300f),
            E(0.45f, 0f, 0.01f, 0.06f, 0.10f, 1.6f, delay: 0.32f, lowHz: 60f))
            .With(T(L, Buzz(6, 60), 0.08f), T(R, Buzz(6, 60), 0.08f, 0.16f), T(L, Buzz(4, 60), 0.08f, 0.32f));

        // ================= Palomitas =================

        /// <summary>Encender la mecha: chisporroteo agudo.</summary>
        public static readonly HapticCue FuseLight = new HapticCue("FuseLight",
            E(0.25f, 0.60f, 0.003f, 0.10f, 0.10f, 1.6f, jitter: 0.6f, highHz: 600f))
            .With(T(R, TriggerEffect.Machine(0, 9, 5, 2, 120, 1), 0.15f));

        /// <summary>Una palomita que estalla en tus manos (seco, crece hacia el final desde PopcornBomb).</summary>
        public static readonly HapticCue PopcornPop = new HapticCue("PopcornPop",
            E(0.20f, 0.45f, 0.001f, 0.02f, 0.03f, 2.6f, lowHz: 120f, highHz: 520f))
            .With(T(B, Kick(2), 0.03f, fallback: 0f)).Gain(0.7f);

        /// <summary>Te quitas la bomba de encima (o te la pasan): golpe y alivio.</summary>
        public static readonly HapticCue PopcornPassed = new HapticCue("PopcornPassed",
            E(0.65f, 0.60f, 0.001f, 0.06f, 0.09f, 2.2f, lowHz: 100f, highHz: 380f))
            .With(T(B, Kick(6), 0.06f));

        /// <summary>Te explota la bomba (el más fuerte del juego): estallido, crepitar y rebotes.</summary>
        public static readonly HapticCue PopcornBlast = new HapticCue("PopcornBlast",
            E(1f, 1f, 0.001f, 0.10f, 0.22f, 2f, lowHz: 60f, highHz: 220f),
            E(0.10f, 0.55f, 0.01f, 0.30f, 0.25f, 1f, delay: 0.08f, jitter: 1f, highHz: 600f),
            E(0.75f, 0.20f, 0.001f, 0.05f, 0.12f, 2.6f, delay: 0.45f, lowHz: 55f),
            E(0.45f, 0.05f, 0.001f, 0.04f, 0.10f, 2.6f, delay: 0.68f, lowHz: 50f))
            .With(T(B, Kick(8), 0.14f), T(B, TriggerEffect.Machine(0, 9, 6, 2, 90, 1), 0.30f, 0.12f),
                  T(B, Kick(6), 0.06f, 0.45f), T(B, Kick(4), 0.05f, 0.68f));

        // ================= Estados =================

        /// <summary>Comer guindilla: fogonazo que quema.</summary>
        public static readonly HapticCue ChiliFlare = new HapticCue("ChiliFlare",
            E(0.65f, 0.70f, 0.003f, 0.09f, 0.22f, 1.6f, jitter: 0.3f, lowHz: 80f, highHz: 420f))
            .With(T(B, TriggerEffect.Machine(0, 9, 7, 3, 70, 1), 0.25f));

        /// <summary>Abrir la lata: "pssst" que se escapa.</summary>
        public static readonly HapticCue CanOpen = new HapticCue("CanOpen",
            E(0.40f, 0.70f, 0.001f, 0.05f, 0.05f, 2.4f, lowHz: 120f, highHz: 500f),
            E(0.05f, 0.40f, 0.02f, 0.12f, 0.12f, 1.2f, delay: 0.06f, jitter: 0.8f, highHz: 700f))
            .With(T(R, Buzz(6, 220), 0.18f));

        /// <summary>Un efecto se está acabando: tic de aviso.</summary>
        public static readonly HapticCue StatusEnding = new HapticCue("StatusEnding",
            E(0.10f, 0.35f, 0.001f, 0.02f, 0.03f, 2.5f, highHz: 500f))
            .With(T(R, Buzz(2, 200), 0.025f, fallback: 0f)).Gain(0.65f);

        // ================= Antifaz =================

        /// <summary>Te vuelves invisible: humo que se desvanece.</summary>
        public static readonly HapticCue CloakFade = new HapticCue("CloakFade",
            E(0.50f, 0.55f, 0.002f, 0.06f, 0.30f, 1.2f, jitter: 0.4f, lowHz: 80f, highHz: 320f))
            .With(T(B, TriggerEffect.VibrationZones(80, 6, 6, 5, 5, 4, 3, 3, 2, 1, 1), 0.30f));

        /// <summary>Robas: tirón y dos "tinks" de botín.</summary>
        public static readonly HapticCue StealSuccess = new HapticCue("StealSuccess",
            E(0.75f, 0.30f, 0.001f, 0.06f, 0.06f, 2.2f, lowHz: 90f),
            E(0.30f, 0.80f, 0.001f, 0.05f, 0.08f, 2.4f, delay: 0.12f, highHz: 700f))
            .With(T(B, Kick(7), 0.06f), T(R, Buzz(6, 240), 0.05f, 0.12f));

        /// <summary>Te roban: tirón y una caída triste.</summary>
        public static readonly HapticCue StolenFrom = new HapticCue("StolenFrom",
            E(0.85f, 0.35f, 0.001f, 0.06f, 0.08f, 2.2f, lowHz: 90f, highHz: 260f),
            E(0.50f, 0f, 0.01f, 0.06f, 0.18f, 1.6f, delay: 0.18f, lowHz: 55f))
            .With(T(B, Kick(7), 0.07f), T(L, Kick(4), 0.10f, 0.18f));

        /// <summary>El robo falla: manotazo al aire.</summary>
        public static readonly HapticCue StealMiss = new HapticCue("StealMiss",
            E(0.20f, 0.50f, 0.005f, 0.05f, 0.06f, 2f, highHz: 300f))
            .With(T(R, Buzz(3, 120), 0.05f));

        /// <summary>Te descubren / reapareces: "puf" seco.</summary>
        public static readonly HapticCue Uncloak = new HapticCue("Uncloak",
            E(0.55f, 0.55f, 0.001f, 0.05f, 0.09f, 2.2f, lowHz: 100f, highHz: 360f))
            .With(T(B, Kick(5), 0.05f));

        /// <summary>Un rival a tiro de robo (pulso del anillo verde).</summary>
        public static readonly HapticCue StealReady = new HapticCue("StealReady",
            E(0.10f, 0.40f, 0.001f, 0.03f, 0.05f, 2.2f, highHz: 520f))
            .With(T(R, Buzz(3, 200), 0.04f, fallback: 0f)).Gain(0.7f);

        // ================= Botín =================

        /// <summary>Coger producto: "tink" claro.</summary>
        public static readonly HapticCue LootGrab = new HapticCue("LootGrab",
            E(0.25f, 0.65f, 0.001f, 0.04f, 0.05f, 2.4f, highHz: 520f))
            .With(T(R, Buzz(3, 230), 0.04f)).Gain(0.6f);

        /// <summary>Saqueo x2: dos "tinks" que suben, el segundo más grande.</summary>
        public static readonly HapticCue LootGrabDouble = new HapticCue("LootGrabDouble",
            E(0.25f, 0.65f, 0.001f, 0.04f, 0.04f, 2.4f, highHz: 560f),
            E(0.45f, 0.85f, 0.001f, 0.05f, 0.09f, 2.4f, delay: 0.11f, highHz: 760f))
            .With(T(R, Buzz(4, 230), 0.04f), T(B, Buzz(5, 250), 0.05f, 0.11f)).Gain(0.75f);

        /// <summary>Rebuscar en la estantería: un roce por cada intento (lo marca el aviso de saquear).</summary>
        public static readonly HapticCue LootRummage = new HapticCue("LootRummage",
            E(0.10f, 0.30f, 0.004f, 0.03f, 0.04f, 1.6f, jitter: 0.7f, highHz: 380f))
            .With(T(R, TriggerEffect.Vibration(0, 1, 70), 0.04f, fallback: 0f)).Gain(0.7f);

        /// <summary>Bolsa casi llena: aviso de peso.</summary>
        public static readonly HapticCue BagAlmostFull = new HapticCue("BagAlmostFull",
            E(0.45f, 0.05f, 0.006f, 0.05f, 0.09f, 2f, lowHz: 60f))
            .With(T(L, Kick(4), 0.05f));

        /// <summary>Bolsa llena: dos golpes sordos y lentos.</summary>
        public static readonly HapticCue BagFull = new HapticCue("BagFull",
            E(0.70f, 0.10f, 0.002f, 0.06f, 0.08f, 2f, lowHz: 60f),
            E(0.70f, 0.10f, 0.002f, 0.06f, 0.12f, 2f, delay: 0.20f, lowHz: 55f))
            .With(T(B, Kick(6), 0.06f), T(B, Kick(6), 0.06f, 0.20f));

        /// <summary>Un tic de la caja registradora (al vender cuenta el dinero).</summary>
        public static readonly HapticCue CashTick = new HapticCue("CashTick",
            E(0.05f, 0.40f, 0.001f, 0.018f, 0.02f, 2.5f, highHz: 600f))
            .With(T(R, Buzz(2, 240), 0.02f, fallback: 0f)).Gain(0.6f);

        /// <summary>Final de la venta: ka-ching (fuerte, los dos) con la campanita vibrando.</summary>
        public static readonly HapticCue CashDone = new HapticCue("CashDone",
            E(0.80f, 0.90f, 0.001f, 0.07f, 0.12f, 2f, lowHz: 120f, highHz: 700f),
            E(0.35f, 0.65f, 0.001f, 0.05f, 0.18f, 1.8f, delay: 0.14f, highHz: 900f))
            .With(T(B, Kick(8), 0.06f), T(B, Buzz(6, 250), 0.16f, 0.14f));

        /// <summary>Se te cae el botín: golpe y productos rebotando.</summary>
        public static readonly HapticCue LootSpill = new HapticCue("LootSpill",
            E(0.75f, 0.30f, 0.001f, 0.06f, 0.10f, 2.2f, lowHz: 70f),
            E(0.10f, 0.55f, 0.001f, 0.03f, 0.04f, 2.4f, delay: 0.12f, highHz: 560f),
            E(0.10f, 0.45f, 0.001f, 0.03f, 0.04f, 2.4f, delay: 0.22f, highHz: 640f),
            E(0.05f, 0.35f, 0.001f, 0.03f, 0.04f, 2.4f, delay: 0.31f, highHz: 700f))
            .With(T(B, Kick(7), 0.06f), T(R, Buzz(4, 230), 0.03f, 0.12f), T(R, Buzz(3, 230), 0.03f, 0.22f));

        /// <summary>Recoges botín del suelo: "tink".</summary>
        public static readonly HapticCue LootAbsorb = new HapticCue("LootAbsorb",
            E(0.25f, 0.65f, 0.001f, 0.04f, 0.05f, 2.4f, highHz: 600f))
            .With(T(R, Buzz(3, 230), 0.04f)).Gain(0.6f);

        /// <summary>Abrir la nevera: la goma que se despega y un "tum" de puerta.</summary>
        public static readonly HapticCue FridgeOpen = new HapticCue("FridgeOpen",
            E(0.05f, 0.40f, 0.03f, 0.05f, 0.03f, 1.2f, jitter: 0.6f, highHz: 300f),
            E(0.55f, 0.10f, 0.002f, 0.04f, 0.09f, 2.4f, delay: 0.09f, lowHz: 70f))
            .With(T(R, TriggerEffect.Bow(0, 4, 4, 6), 0.12f), T(B, Kick(5), 0.05f, 0.09f));

        /// <summary>Se abre la caja de venta: mecanismo que gira y "clonc".</summary>
        public static readonly HapticCue VaultOpen = new HapticCue("VaultOpen",
            E(0.35f, 0.10f, 0.05f, 0.30f, 0.12f, 1.2f, pulseHz: 25f, duty: 0.6f, lowHz: 50f),
            E(0.55f, 0.25f, 0.001f, 0.04f, 0.09f, 2.4f, delay: 0.5f, lowHz: 75f))
            .With(T(B, TriggerEffect.Machine(0, 9, 4, 1, 25, 2), 0.45f), T(B, Kick(6), 0.05f, 0.5f));

        /// <summary>Vender en marcha: cada paso del dial (tensión que sube; lo marca el aviso de vender).</summary>
        public static readonly HapticCue SellStep = new HapticCue("SellStep",
            E(0.15f, 0.35f, 0.002f, 0.025f, 0.03f, 2.2f, highHz: 420f))
            .With(T(R, Buzz(2, 180), 0.03f, fallback: 0f)).Gain(0.6f);

        // ================= Caja de objetos y ruleta =================

        /// <summary>Coger una caja: "tum" de cartón.</summary>
        public static readonly HapticCue BoxPickup = new HapticCue("BoxPickup",
            E(0.60f, 0.40f, 0.001f, 0.05f, 0.08f, 2.2f, lowHz: 90f, highHz: 260f))
            .With(T(B, Kick(5), 0.05f));

        /// <summary>Caja con el inventario lleno: "no".</summary>
        public static readonly HapticCue BoxFull = new HapticCue("BoxFull",
            E(0.50f, 0.10f, 0.002f, 0.07f, 0.04f, 1.6f, lowHz: 60f),
            E(0.40f, 0.10f, 0.002f, 0.06f, 0.05f, 1.6f, delay: 0.14f, lowHz: 60f))
            .With(T(B, TriggerEffect.Vibration(0, 4, 25), 0.06f), T(B, TriggerEffect.Vibration(0, 3, 25), 0.06f, 0.14f));

        /// <summary>Un tic de la ruleta.</summary>
        public static readonly HapticCue RouletteTick = new HapticCue("RouletteTick",
            E(0.05f, 0.35f, 0.001f, 0.018f, 0.02f, 2.5f, highHz: 640f))
            .With(T(R, Buzz(2, 240), 0.02f, fallback: 0f)).Gain(0.6f);

        /// <summary>La ruleta se para: "clac" con premio.</summary>
        public static readonly HapticCue RouletteStop = new HapticCue("RouletteStop",
            E(0.55f, 0.75f, 0.001f, 0.05f, 0.09f, 2.2f, lowHz: 110f, highHz: 520f))
            .With(T(B, Kick(6), 0.06f));

        // ================= Despertador-mina =================

        /// <summary>Pisas un despertador-mina y se te pega: golpe seco con peso (luego entra el timbre continuo).</summary>
        public static readonly HapticCue AlarmStuck = new HapticCue("AlarmStuck",
            E(0.85f, 0.55f, 0.001f, 0.06f, 0.12f, 2.2f, lowHz: 75f, highHz: 260f))
            .With(T(B, Kick(7), 0.07f));

        /// <summary>Alivio: el despertador por fin calla (oleada suave que se va).</summary>
        public static readonly HapticCue Relief = new("Relief",
            E(0.35f, 0.05f, 0.02f, 0.04f, 0.35f, 1f, lowHz: 50f));

        // ================= Enemigo =================

        /// <summary>El enemigo te ve: sobresalto seco y un latido fuerte.</summary>
        public static readonly HapticCue EnemyAlert = new HapticCue("EnemyAlert",
            E(0.45f, 0.65f, 0.001f, 0.03f, 0.06f, 2.4f, lowHz: 90f, highHz: 420f),
            E(0.65f, 0.05f, 0.03f, 0.03f, 0.10f, 1.3f, delay: 0.12f, lowHz: 55f))
            .With(T(B, Buzz(6, 200), 0.04f), T(B, Kick(6), 0.08f, 0.12f));

        /// <summary>El enemigo te atrapa (fuerte).</summary>
        public static readonly HapticCue EnemyCaught = new HapticCue("EnemyCaught",
            E(1f, 0.65f, 0.001f, 0.06f, 0.20f, 2.2f, lowHz: 70f, highHz: 240f),
            E(0.60f, 0.05f, 0.001f, 0.04f, 0.12f, 2.6f, delay: 0.38f, lowHz: 55f))
            .With(T(B, Kick(8), 0.10f), T(B, Kick(5), 0.06f, 0.38f));

        /// <summary>Pisada pesada del enemigo cerca (grave; se escala con la distancia).</summary>
        public static readonly HapticCue EnemyStep = new HapticCue("EnemyStep",
            E(0.60f, 0.05f, 0.004f, 0.035f, 0.09f, 2.2f, lowHz: 50f))
            .With(T(L, Kick(2), 0.05f, fallback: 0f)).Gain(0.6f);

        /// <summary>Latido (grave, ataque BLANDO): lub-dub. Ningún otro efecto es así de redondo.</summary>
        public static readonly HapticCue Heartbeat = new HapticCue("Heartbeat",
            E(0.50f, 0f, 0.035f, 0.03f, 0.08f, 1.2f, lowHz: 55f),
            E(0.32f, 0f, 0.035f, 0.02f, 0.09f, 1.2f, delay: 0.19f, lowHz: 50f))
            .With(T(L, Kick(2), 0.06f, fallback: 0f), T(L, Kick(1), 0.05f, 0.19f, 0f)).Gain(0.7f);

        // ================= Estamina =================

        /// <summary>Te quedas sin aire: el cuerpo cede (grave, largo).</summary>
        public static readonly HapticCue Exhausted = new HapticCue("Exhausted",
            E(0.70f, 0.10f, 0.005f, 0.09f, 0.32f, 1.2f, lowHz: 55f))
            .With(T(L, Kick(5), 0.10f));

        /// <summary>Estamina recuperada del todo: oleada.</summary>
        public static readonly HapticCue StaminaFull = new HapticCue("StaminaFull",
            E(0.35f, 0.25f, 0.12f, 0.04f, 0.25f, 1.2f, lowHz: 60f, highHz: 300f))
            .With(T(R, TriggerEffect.Vibration(0, 3, 60), 0.15f));

        /// <summary>Sin estamina para eso: un intento ahogado.</summary>
        public static readonly HapticCue StaminaRefused = new HapticCue("StaminaRefused",
            E(0.55f, 0.10f, 0.005f, 0.06f, 0.08f, 1.8f, lowHz: 55f))
            .With(T(R, TriggerEffect.Vibration(0, 4, 25), 0.07f));

        // ================= Conductos =================

        /// <summary>Meterse en el conducto: chapa hueca.</summary>
        public static readonly HapticCue VentEnter = new HapticCue("VentEnter",
            E(0.65f, 0.50f, 0.001f, 0.06f, 0.12f, 2.2f, lowHz: 80f, highHz: 340f))
            .With(T(B, TriggerEffect.Machine(0, 9, 6, 2, 60, 1), 0.12f));

        /// <summary>Salir del conducto: "pop" de la rejilla.</summary>
        public static readonly HapticCue VentExit = new HapticCue("VentExit",
            E(0.55f, 0.55f, 0.001f, 0.05f, 0.08f, 2.4f, lowHz: 110f, highHz: 380f))
            .With(T(B, Kick(5), 0.05f));

        // ================= Partida =================

        /// <summary>Tic del cronómetro (últimos 10 s).</summary>
        public static readonly HapticCue TimerTick = new HapticCue("TimerTick",
            E(0.05f, 0.40f, 0.001f, 0.025f, 0.03f, 2.5f, highHz: 400f))
            .With(T(R, Buzz(2, 200), 0.025f, fallback: 0f)).Gain(0.65f);

        /// <summary>Últimos 3 s: golpe de reloj en todo el mando.</summary>
        public static readonly HapticCue TimerTickUrgent = new HapticCue("TimerTickUrgent",
            E(0.65f, 0.55f, 0.001f, 0.05f, 0.07f, 2.2f, lowHz: 90f, highHz: 300f))
            .With(T(B, Kick(6), 0.05f));

        /// <summary>Fin de partida (fuerte, larga cola).</summary>
        public static readonly HapticCue MatchEnd = new HapticCue("MatchEnd",
            E(0.85f, 0.60f, 0.002f, 0.14f, 0.70f, 1.3f, lowHz: 70f, highHz: 220f))
            .With(T(B, Kick(8), 0.12f), T(B, TriggerEffect.VibrationZones(40, 5, 5, 4, 4, 3, 3, 2, 2, 1, 1), 0.5f, 0.12f));

        /// <summary>Cuenta atrás 3, 2, 1.</summary>
        public static readonly HapticCue CountdownTick = new HapticCue("CountdownTick",
            E(0.45f, 0.50f, 0.001f, 0.05f, 0.06f, 2.2f, lowHz: 100f, highHz: 400f))
            .With(T(B, Kick(3), 0.05f)).Gain(0.75f);

        /// <summary>¡Ya! (fuerte, salida).</summary>
        public static readonly HapticCue CountdownGo = new HapticCue("CountdownGo",
            E(0.80f, 0.75f, 0.001f, 0.08f, 0.22f, 1.8f, lowHz: 90f, highHz: 320f))
            .With(T(B, Kick(8), 0.10f));

        /// <summary>Anuncio de evento: ding-dong.</summary>
        public static readonly HapticCue Announce = new HapticCue("Announce",
            E(0.20f, 0.55f, 0.002f, 0.06f, 0.10f, 1.6f, highHz: 700f),
            E(0.40f, 0.45f, 0.002f, 0.06f, 0.18f, 1.6f, delay: 0.22f, lowHz: 120f, highHz: 520f))
            .With(T(R, Buzz(5, 230), 0.06f), T(L, Buzz(5, 160), 0.08f, 0.22f));

        /// <summary>El reloj se acelera: tictac que se aprieta.</summary>
        public static readonly HapticCue ClockRush = new HapticCue("ClockRush",
            E(0.05f, 0.40f, 0.001f, 0.02f, 0.02f, 2.5f, highHz: 400f),
            E(0.05f, 0.45f, 0.001f, 0.02f, 0.02f, 2.5f, delay: 0.14f, highHz: 440f),
            E(0.05f, 0.50f, 0.001f, 0.02f, 0.02f, 2.5f, delay: 0.24f, highHz: 480f),
            E(0.20f, 0.55f, 0.001f, 0.02f, 0.03f, 2.5f, delay: 0.31f, lowHz: 100f, highHz: 520f),
            E(0.55f, 0.45f, 0.001f, 0.04f, 0.10f, 2.2f, delay: 0.36f, lowHz: 80f, highHz: 300f))
            .With(T(B, TriggerEffect.Galloping(0, 9, 2, 5, 6), 0.36f), T(B, Kick(6), 0.06f, 0.36f));

        /// <summary>Pasas a ir primero: subida.</summary>
        public static readonly HapticCue LeadGained = new HapticCue("LeadGained",
            E(0.05f, 0.45f, 0.002f, 0.025f, 0.03f, 2.4f, highHz: 520f),
            E(0.20f, 0.60f, 0.002f, 0.03f, 0.07f, 2.4f, delay: 0.08f, highHz: 760f))
            .With(T(R, Buzz(4, 200), 0.03f), T(R, Buzz(6, 250), 0.04f, 0.08f));

        /// <summary>Te quitan el primer puesto: bajada grave.</summary>
        public static readonly HapticCue LeadLost = new HapticCue("LeadLost",
            E(0.45f, 0f, 0.01f, 0.04f, 0.06f, 1.8f, lowHz: 80f),
            E(0.35f, 0f, 0.01f, 0.04f, 0.10f, 1.8f, delay: 0.12f, lowHz: 55f))
            .With(T(L, Kick(4), 0.05f), T(L, Kick(3), 0.06f, 0.12f));

        /// <summary>Victoria: golpe y redoble que sube.</summary>
        public static readonly HapticCue Victory = new HapticCue("Victory",
            E(0.80f, 0.65f, 0.001f, 0.07f, 0.20f, 2f, lowHz: 80f, highHz: 320f),
            E(0.05f, 0.45f, 0.001f, 0.02f, 0.03f, 2.5f, delay: 0.30f, highHz: 600f),
            E(0.05f, 0.50f, 0.001f, 0.02f, 0.03f, 2.5f, delay: 0.38f, highHz: 700f),
            E(0.20f, 0.60f, 0.001f, 0.025f, 0.05f, 2.5f, delay: 0.46f, highHz: 820f),
            E(0.55f, 0.55f, 0.01f, 0.12f, 0.50f, 1.3f, delay: 0.56f, lowHz: 90f, highHz: 400f))
            .With(T(B, Kick(8), 0.08f), T(B, TriggerEffect.Galloping(0, 9, 1, 3, 12), 0.26f, 0.30f), T(B, Kick(7), 0.10f, 0.56f));

        /// <summary>Derrota: dos golpes que caen.</summary>
        public static readonly HapticCue Defeat = new HapticCue("Defeat",
            E(0.60f, 0.10f, 0.01f, 0.07f, 0.20f, 1.6f, lowHz: 70f),
            E(0.40f, 0f, 0.03f, 0.09f, 0.45f, 1.2f, delay: 0.35f, lowHz: 45f))
            .With(T(L, Kick(5), 0.08f), T(L, Kick(3), 0.12f, 0.35f));

        /// <summary>Empate: neutro.</summary>
        public static readonly HapticCue Draw = new HapticCue("Draw",
            E(0.45f, 0.35f, 0.002f, 0.06f, 0.20f, 1.8f, lowHz: 80f, highHz: 300f))
            .With(T(B, Kick(4), 0.06f));

        /// <summary>Fuego artificial: "pum" lejano y chisporroteo.</summary>
        public static readonly HapticCue FireworkFar = new HapticCue("FireworkFar",
            E(0.35f, 0.10f, 0.002f, 0.03f, 0.12f, 2f, lowHz: 50f),
            E(0.02f, 0.25f, 0.02f, 0.10f, 0.15f, 1f, delay: 0.05f, jitter: 1f, highHz: 500f))
            .With(T(B, Kick(2), 0.04f, fallback: 0f)).Gain(0.6f);

        // ================= Menús =================

        /// <summary>Mover la selección: tic nítido (y en el gatillo derecho).</summary>
        public static readonly HapticCue MenuMove = new HapticCue("MenuMove",
            E(0.05f, 0.30f, 0.001f, 0.018f, 0.02f, 2.5f, highHz: 500f))
            .With(T(R, Buzz(1, 220), 0.02f, fallback: 0f)).Gain(0.6f);

        /// <summary>Confirmar.</summary>
        public static readonly HapticCue MenuConfirm = new HapticCue("MenuConfirm",
            E(0.30f, 0.55f, 0.001f, 0.04f, 0.04f, 2.4f, lowHz: 120f, highHz: 480f))
            .With(T(B, Kick(3), 0.04f)).Gain(0.7f);

        /// <summary>Volver (grave).</summary>
        public static readonly HapticCue MenuBack = new HapticCue("MenuBack",
            E(0.45f, 0.10f, 0.002f, 0.04f, 0.04f, 2.2f, lowHz: 80f))
            .With(T(L, Kick(2), 0.04f)).Gain(0.7f);

        /// <summary>Cambiar de personaje.</summary>
        public static readonly HapticCue CharacterStep = new HapticCue("CharacterStep",
            E(0.10f, 0.40f, 0.001f, 0.025f, 0.03f, 2.5f, lowHz: 120f, highHz: 520f))
            .With(T(R, Buzz(2, 220), 0.025f, fallback: 0f)).Gain(0.65f);

        /// <summary>Personaje listo: "¡clac!" con cuerpo.</summary>
        public static readonly HapticCue CharacterReady = new HapticCue("CharacterReady",
            E(0.70f, 0.60f, 0.001f, 0.06f, 0.12f, 2f, lowHz: 90f, highHz: 400f))
            .With(T(B, Kick(7), 0.07f));
        // ================= Firmas de cada objeto (al usarlo / lanzarlo) =================
        // Cada uno tiene un ritmo y una mano distintos para reconocerlo con los ojos cerrados.

        /// <summary>Plátano: "flick" de muñeca y la cáscara girando (aleteo rápido en la derecha).</summary>
        public static readonly HapticCue ThrowBanana = new HapticCue("ThrowBanana",
            E(0.20f, 0.75f, 0.003f, 0.04f, 0.04f, 2.4f, highHz: 460f),
            E(0f, 0.40f, 0.005f, 0.14f, 0.06f, 1.2f, delay: 0.05f, pulseHz: 28f, duty: 0.45f, highHz: 520f))
            .With(T(R, Buzz(6, 200), 0.05f), T(R, TriggerEffect.Machine(0, 9, 4, 1, 180, 1), 0.14f, 0.05f));

        /// <summary>Tomate: lanzamiento por encima (carga grave que crece) y suelta con fuerza.</summary>
        public static readonly HapticCue ThrowTomato = new HapticCue("ThrowTomato",
            E(0.55f, 0.10f, 0.08f, 0.02f, 0.02f, 1.4f, lowHz: 80f),
            E(0.60f, 0.70f, 0.001f, 0.05f, 0.09f, 2.2f, delay: 0.10f, lowHz: 110f, highHz: 300f))
            .With(T(L, TriggerEffect.Vibration(0, 4, 30), 0.10f), T(R, Kick(7), 0.06f, 0.10f));

        /// <summary>Hongo: lanzamiento blando y esponjoso ("boing": dos rebotes graves que bajan).</summary>
        public static readonly HapticCue ThrowMushroom = new HapticCue("ThrowMushroom",
            E(0.55f, 0.20f, 0.01f, 0.05f, 0.08f, 1.4f, lowHz: 70f),
            E(0.35f, 0.15f, 0.01f, 0.04f, 0.08f, 1.4f, delay: 0.12f, lowHz: 60f),
            E(0.18f, 0.05f, 0.01f, 0.03f, 0.08f, 1.4f, delay: 0.22f, lowHz: 55f))
            .With(T(B, TriggerEffect.Vibration(0, 5, 18), 0.25f));

        /// <summary>Palomitas: clic del mechero y la mecha chisporroteando (ruido agudo que dura).</summary>
        public static readonly HapticCue UsePopcorn = new HapticCue("UsePopcorn",
            E(0.40f, 0.70f, 0.001f, 0.03f, 0.03f, 2.4f, lowHz: 140f, highHz: 600f),
            E(0.05f, 0.45f, 0.01f, 0.30f, 0.15f, 1f, delay: 0.06f, jitter: 0.9f, highHz: 700f))
            .With(T(R, Kick(5), 0.03f), T(R, TriggerEffect.Machine(0, 9, 5, 1, 150, 1), 0.35f, 0.06f));

        /// <summary>Guindilla: mordisco (dos crujidos) y el fuego que sube por todo el mando.</summary>
        public static readonly HapticCue UseChili = new HapticCue("UseChili",
            E(0.50f, 0.60f, 0.001f, 0.03f, 0.03f, 2.4f, jitter: 0.5f, highHz: 400f),
            E(0.50f, 0.60f, 0.001f, 0.03f, 0.03f, 2.4f, delay: 0.09f, jitter: 0.5f, highHz: 400f),
            E(0.70f, 0.75f, 0.12f, 0.12f, 0.25f, 1.2f, delay: 0.18f, jitter: 0.35f, lowHz: 80f, highHz: 420f))
            .With(T(B, Kick(5), 0.03f), T(B, Kick(5), 0.03f, 0.09f), T(B, TriggerEffect.Machine(0, 9, 7, 3, 70, 1), 0.40f, 0.18f));

        /// <summary>Bebida energética: "pssst" de la lata y tres tragos graves; luego el subidón (zumbido agudo).</summary>
        public static readonly HapticCue UseEnergyDrink = new HapticCue("UseEnergyDrink",
            E(0.30f, 0.70f, 0.001f, 0.05f, 0.08f, 2f, jitter: 0.7f, highHz: 600f),
            E(0.50f, 0f, 0.01f, 0.04f, 0.05f, 1.6f, delay: 0.16f, lowHz: 60f),
            E(0.50f, 0f, 0.01f, 0.04f, 0.05f, 1.6f, delay: 0.30f, lowHz: 60f),
            E(0.50f, 0f, 0.01f, 0.04f, 0.05f, 1.6f, delay: 0.44f, lowHz: 60f),
            E(0.10f, 0.55f, 0.05f, 0.15f, 0.20f, 1.2f, delay: 0.56f, jitter: 0.5f, highHz: 700f))
            .With(T(R, Buzz(5, 230), 0.08f), T(L, Kick(3), 0.04f, 0.16f), T(L, Kick(3), 0.04f, 0.30f), T(L, Kick(3), 0.04f, 0.44f),
                  T(B, TriggerEffect.Vibration(0, 5, 200), 0.3f, 0.56f));

        /// <summary>Paso dentro de la espuma del extintor: blando, se hunde y suelta (sin golpe seco).</summary>
        public static readonly HapticCue FoamStep = new HapticCue("FoamStep",
            E(0.34f, 0.10f, 0.03f, 0.04f, 0.09f, 1.3f, jitter: 0.3f, lowHz: 60f, highHz: 200f),
            E(0.04f, 0.20f, 0.01f, 0.03f, 0.05f, 1.5f, delay: 0.09f, jitter: 0.6f, highHz: 420f))
            .With(T(R, Kick(2), 0.05f, fallback: 0f)).Gain(0.7f);

        /// <summary>Extintor vacío: tres toses cada vez más flojas.</summary>
        public static readonly HapticCue FoamEmpty = new HapticCue("FoamEmpty",
            E(0.45f, 0.55f, 0.002f, 0.04f, 0.05f, 1.8f, jitter: 0.5f, lowHz: 80f, highHz: 420f),
            E(0.30f, 0.38f, 0.002f, 0.035f, 0.05f, 1.8f, delay: 0.14f, jitter: 0.5f, lowHz: 75f, highHz: 380f),
            E(0.16f, 0.22f, 0.002f, 0.03f, 0.05f, 1.8f, delay: 0.31f, jitter: 0.5f, lowHz: 70f, highHz: 340f))
            .With(T(R, Kick(5), 0.05f), T(R, Kick(3), 0.05f, 0.14f), T(R, Kick(2), 0.05f, 0.31f));

        // ================= Círculos de acción =================

        /// <summary>El círculo de saquear o de vender se completa: "tap" seco y nítido.</summary>
        public static readonly HapticCue DialComplete = new HapticCue("DialComplete",
            E(0.40f, 0.90f, 0.001f, 0.035f, 0.04f, 2.6f, lowHz: 140f, highHz: 600f))
            .With(T(B, Buzz(5, 220), 0.035f)).Gain(0.65f);
    }
}