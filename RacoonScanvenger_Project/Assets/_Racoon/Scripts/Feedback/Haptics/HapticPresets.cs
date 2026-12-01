namespace Racoon.Feedback.Vibration
{
    /// <summary>
    /// Biblioteca de efectos. Para que no se confundan entre sí, cada uno tiene una FIRMA hecha de cuatro cosas:
    ///  1. Nivel (rango dinámico): susurro (≤0.08) · ligero (0.1-0.25) · medio (0.3-0.5) · fuerte (0.6-1).
    ///     Lo cotidiano casi no se nota; solo lo importante (derribos, cargados, final) llena los motores.
    ///  2. Motor: solo agudo/derecha = clics, tintineos, roces (objetos, interfaz) · solo grave/izquierda = peso,
    ///     latido, golpes sordos · los dos = impactos de verdad.
    ///  3. Ataque: seco (instantáneo, golpes) · creciente (dash, levantarse: algo que "arranca") · blando (latido).
    ///  4. Ritmo: un toque · doble (confirmaciones, "no") · rebotes que decaen (caídas) · redoble (dinero, x2).
    /// Las frecuencias (lowHz/highHz) solo las usa el HD Rumble del Pro Controller de Switch.
    /// </summary>
    public static class HapticPresets
    {
        static HapticEnvelope E(float low, float high, float attack, float hold, float release,
            float power = 1.6f, float delay = 0f, float pulseHz = 0f, float duty = 0.5f, float jitter = 0f,
            float lowHz = 0f, float highHz = 0f) =>
            new(low, high, attack, hold, release, power, delay, pulseHz, duty, jitter, lowHz, highHz);

        // ================= Locomoción =================

        /// <summary>Pisada (susurro, solo agudo): un roce de almohadilla apenas perceptible.</summary>
        public static readonly HapticCue StepRun = new("StepRun",
            E(0f, 0.05f, 0.002f, 0.008f, 0.02f, 2.5f, highHz: 240f));

        /// <summary>Pisada andando: todavía más leve.</summary>
        public static readonly HapticCue StepWalk = new("StepWalk",
            E(0f, 0.03f, 0.002f, 0.006f, 0.015f, 2.5f, highHz: 220f));

        /// <summary>Peso de la bolsa en cada pisada (solo grave, blando): se suma a la pisada cuando vas cargado.</summary>
        public static readonly HapticCue StepWeight = new("StepWeight",
            E(0.14f, 0f, 0.015f, 0.02f, 0.07f, 1.4f, lowHz: 70f));

        /// <summary>Dash (medio, CRECIENTE): el aire sube y se corta, sin golpe. Nada que ver con un impacto.</summary>
        public static readonly HapticCue Dash = new("Dash",
            E(0.06f, 0.30f, 0.07f, 0.02f, 0.10f, 2.5f, jitter: 0.35f, highHz: 380f),
            E(0.18f, 0f, 0.05f, 0.0f, 0.08f, 2f, lowHz: 90f));

        /// <summary>Rebote contra pared (medio, solo grave, seco): un "tum" sordo.</summary>
        public static readonly HapticCue Bump = new("Bump",
            E(0.45f, 0.05f, 0.001f, 0.025f, 0.10f, 2.8f, lowHz: 70f));

        /// <summary>Resbalón: roce áspero que acelera (agudo con ruido) y culetazo (grave fuerte) con un rebote.</summary>
        public static readonly HapticCue Slip = new("Slip",
            E(0f, 0.22f, 0.20f, 0.05f, 0.05f, 1f, jitter: 0.8f, highHz: 520f),
            E(0.70f, 0.15f, 0.001f, 0.03f, 0.16f, 2.6f, delay: 0.32f, lowHz: 65f),
            E(0.25f, 0f, 0.001f, 0.02f, 0.10f, 2.6f, delay: 0.56f, lowHz: 60f));

        /// <summary>Levantarse (ligero, creciente, grave): empujar el suelo.</summary>
        public static readonly HapticCue GetUp = new("GetUp",
            E(0.15f, 0f, 0.10f, 0.02f, 0.06f, 2f, lowHz: 100f));

        // ================= Combate =================

        /// <summary>Puñetazo al aire (ligero, solo agudo, muy corto): un latigazo.</summary>
        public static readonly HapticCue PunchSwing = new("PunchSwing",
            E(0f, 0.16f, 0.004f, 0.01f, 0.03f, 2.5f, highHz: 320f));

        /// <summary>Soltar el cargado (fuerte, seco, los dos): toda la tensión de golpe.</summary>
        public static readonly HapticCue PunchChargedRelease = new("PunchChargedRelease",
            E(0.65f, 0.40f, 0.001f, 0.05f, 0.14f, 2.4f, lowHz: 90f, highHz: 260f));

        /// <summary>Carga completa (ligero, solo agudo, doble clic rápido).</summary>
        public static readonly HapticCue ChargeReady = new("ChargeReady",
            E(0f, 0.28f, 0.001f, 0.012f, 0.02f, 2.5f, highHz: 640f),
            E(0f, 0.22f, 0.001f, 0.012f, 0.03f, 2.5f, delay: 0.06f, highHz: 700f));

        /// <summary>Tu golpe conecta (medio): crack agudo, hueco (impact frame) y cuerpo grave corto.</summary>
        public static readonly HapticCue HitConfirm = new("HitConfirm",
            E(0f, 0.45f, 0.001f, 0.015f, 0.025f, 2.5f, highHz: 360f),
            E(0.30f, 0f, 0.003f, 0.02f, 0.07f, 2.4f, delay: 0.07f, lowHz: 120f));

        /// <summary>Tu golpe derriba (fuerte): crack, hueco más largo y un retumbe gordo que tarda en irse.</summary>
        public static readonly HapticCue HitConfirmHeavy = new("HitConfirmHeavy",
            E(0.1f, 0.80f, 0.001f, 0.025f, 0.04f, 2.5f, highHz: 320f),
            E(0.85f, 0.2f, 0.002f, 0.05f, 0.30f, 1.8f, delay: 0.11f, lowHz: 75f));

        /// <summary>Recibes un golpe ligero (medio, grave, seco y corto; con dirección).</summary>
        public static readonly HapticCue HitLight = new("HitLight",
            E(0.40f, 0.12f, 0.001f, 0.02f, 0.08f, 2.6f, lowHz: 100f, highHz: 260f));

        /// <summary>Recibes el derribo (fuerte): impacto, vuelo silencioso y rebotes contra el suelo que decaen.</summary>
        public static readonly HapticCue HitHeavy = new("HitHeavy",
            E(1f, 0.6f, 0.001f, 0.04f, 0.12f, 2.4f, lowHz: 85f, highHz: 240f),
            E(0.75f, 0.15f, 0.001f, 0.03f, 0.12f, 2.6f, delay: 0.40f, lowHz: 60f),
            E(0.40f, 0f, 0.001f, 0.02f, 0.10f, 2.6f, delay: 0.62f, lowHz: 55f),
            E(0.18f, 0f, 0.001f, 0.02f, 0.08f, 2.6f, delay: 0.78f, lowHz: 50f));

        /// <summary>Cada pulsación para levantarte (ligero, agudo): crece con el progreso desde PlayerHaptics.</summary>
        public static readonly HapticCue RecoveryMash = new("RecoveryMash",
            E(0.04f, 0.14f, 0.002f, 0.012f, 0.03f, 2.2f, highHz: 300f));

        /// <summary>Te levantas tras machacar (medio, creciente, los dos).</summary>
        public static readonly HapticCue RecoveryDone = new("RecoveryDone",
            E(0.25f, 0.25f, 0.08f, 0.03f, 0.10f, 2f, lowHz: 110f, highHz: 320f));

        // ================= Objetos =================

        /// <summary>Usar objeto (ligero-medio, los dos, corto).</summary>
        public static readonly HapticCue UseItem = new("UseItem",
            E(0.18f, 0.18f, 0.003f, 0.03f, 0.06f, 2.2f, lowHz: 140f, highHz: 300f));

        /// <summary>Cambiar de objeto (ligero, solo agudo): clic-clac mecánico.</summary>
        public static readonly HapticCue SwitchItem = new("SwitchItem",
            E(0f, 0.14f, 0.001f, 0.008f, 0.015f, 2.5f, highHz: 520f),
            E(0f, 0.10f, 0.001f, 0.008f, 0.02f, 2.5f, delay: 0.05f, highHz: 420f));

        /// <summary>No se puede (ligero, grave con zumbido de "error"): bzz-bzz.</summary>
        public static readonly HapticCue Refused = new("Refused",
            E(0.18f, 0f, 0.005f, 0.07f, 0.01f, 1f, pulseHz: 30f, duty: 0.5f, lowHz: 60f),
            E(0.18f, 0f, 0.005f, 0.07f, 0.02f, 1f, delay: 0.14f, pulseHz: 30f, duty: 0.5f, lowHz: 60f));

        // ================= Botín =================

        /// <summary>Coger producto (ligero, solo agudo, cortísimo): "tink".</summary>
        public static readonly HapticCue LootGrab = new("LootGrab",
            E(0f, 0.18f, 0.001f, 0.01f, 0.025f, 2.5f, highHz: 520f));

        /// <summary>Saqueo x2: tres "tinks" que suben.</summary>
        public static readonly HapticCue LootGrabDouble = new("LootGrabDouble",
            E(0f, 0.15f, 0.001f, 0.01f, 0.02f, 2.5f, highHz: 560f),
            E(0f, 0.20f, 0.001f, 0.01f, 0.02f, 2.5f, delay: 0.06f, highHz: 700f),
            E(0.05f, 0.26f, 0.001f, 0.012f, 0.03f, 2.5f, delay: 0.12f, highHz: 840f));

        /// <summary>Bolsa llena (medio, solo grave): dos golpes sordos y lentos.</summary>
        public static readonly HapticCue BagFull = new("BagFull",
            E(0.30f, 0f, 0.004f, 0.03f, 0.08f, 2f, lowHz: 60f),
            E(0.30f, 0f, 0.004f, 0.03f, 0.12f, 2f, delay: 0.20f, lowHz: 55f));

        /// <summary>Un tic de la caja registradora (susurro-ligero, agudo).</summary>
        public static readonly HapticCue CashTick = new("CashTick",
            E(0f, 0.12f, 0.001f, 0.006f, 0.015f, 2.5f, highHz: 600f));

        /// <summary>Final de la venta: ka-ching (medio, los dos) con la campanita vibrando.</summary>
        public static readonly HapticCue CashDone = new("CashDone",
            E(0.30f, 0.40f, 0.001f, 0.04f, 0.12f, 2f, lowHz: 120f, highHz: 700f),
            E(0f, 0.14f, 0.01f, 0.12f, 0.12f, 1f, delay: 0.05f, pulseHz: 28f, duty: 0.5f, highHz: 900f));

        // ================= Partida =================

        /// <summary>Tic del cronómetro (ligero, solo agudo): un reloj.</summary>
        public static readonly HapticCue TimerTick = new("TimerTick",
            E(0f, 0.12f, 0.001f, 0.01f, 0.02f, 2.5f, highHz: 400f));

        /// <summary>Últimos 3 s (medio, los dos).</summary>
        public static readonly HapticCue TimerTickUrgent = new("TimerTickUrgent",
            E(0.25f, 0.20f, 0.001f, 0.025f, 0.06f, 2.2f, lowHz: 90f, highHz: 300f));

        /// <summary>Fin de partida (fuerte, larga cola).</summary>
        public static readonly HapticCue MatchEnd = new("MatchEnd",
            E(0.6f, 0.4f, 0.002f, 0.12f, 0.7f, 1.3f, lowHz: 70f, highHz: 220f));

        /// <summary>Latido (ligero, solo grave, ataque BLANDO): lub-dub. Ningún otro efecto es así de redondo.</summary>
        public static readonly HapticCue Heartbeat = new("Heartbeat",
            E(0.20f, 0f, 0.04f, 0.02f, 0.07f, 1.2f, lowHz: 55f),
            E(0.12f, 0f, 0.04f, 0.01f, 0.08f, 1.2f, delay: 0.19f, lowHz: 50f));
    }
}
