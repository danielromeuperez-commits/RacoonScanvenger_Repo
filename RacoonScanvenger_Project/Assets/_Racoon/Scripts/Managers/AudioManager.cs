using UnityEngine;
using UnityEngine.SceneManagement;

public class AudioManager : MonoBehaviour
{
    private static AudioManager instance;
    private static bool creatingFallback;
    private bool isFallback;

    public static AudioManager Instance
    {
        get
        {
            if (instance == null && Application.isPlaying)
            {
                // Escena de nivel abierta sin pasar por el menú (que es donde vive el AudioManager): se crea uno
                // vacío y sin sonidos para que las llamadas no revienten con NullReferenceException.
                Debug.LogWarning("No hay AudioManager en la escena (¿arrancaste sin pasar por SCN_MainMenu?). Se crea uno vacío: no sonará nada.");
                creatingFallback = true;
                new GameObject("AudioManager (fallback)").AddComponent<AudioManager>();
                creatingFallback = false;
            }

            return instance;
        }
    }

    [Header("Audio Sources")]
    public AudioSource musicSource;
    public AudioSource sfxSource;

    [Header("Audio Libraries")]
    public AudioClip[] musicLibrary;
    public AudioClip[] sfxLibrary;

    private float masterVolume = 1f;
    private float musicVolume = 1f;
    private float sfxVolume = 1f;

    private float musicFadeMultiplier = 1f;

    private void Awake()
    {
        // Un AudioManager real (el del menú) sustituye al vacío de emergencia.
        if (instance != null && instance.isFallback && !creatingFallback)
        {
            Destroy(instance.gameObject);
            instance = null;
        }

        if (instance == null)
        {
            instance = this;
            isFallback = creatingFallback;
            DontDestroyOnLoad(gameObject);

            CreateAudioSourcesIfNeeded();

            LoadAudioSettings();
            ApplyVolumes();
        }
        else
        {
            Destroy(gameObject);
        }
    }

    private void OnEnable()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDisable()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        CreateAudioSourcesIfNeeded();
        RefreshAudioVolumes();
    }

    private void CreateAudioSourcesIfNeeded()
    {
        if (musicSource == null)
        {
            GameObject musicObject = new GameObject("MusicSource");
            musicObject.transform.SetParent(transform);

            musicSource = musicObject.AddComponent<AudioSource>();
            musicSource.playOnAwake = false;
            musicSource.loop = true;
        }

        if (sfxSource == null)
        {
            GameObject sfxObject = new GameObject("SFXSource");
            sfxObject.transform.SetParent(transform);

            sfxSource = sfxObject.AddComponent<AudioSource>();
            sfxSource.playOnAwake = false;
            sfxSource.loop = false;
        }
    }

    public void PlayMusic(int musicToPlay)

    {
        CreateAudioSourcesIfNeeded();
        if (musicSource == null) return;
        if (musicLibrary == null || musicLibrary.Length == 0) return;
        if (musicToPlay < 0 || musicToPlay >= musicLibrary.Length) return;

        AudioClip selectedClip = musicLibrary[musicToPlay];

        LoadAudioSettings();
        ResetMusicFadeMultiplier();

        musicSource.clip = selectedClip;
        musicSource.loop = true;

        ApplyVolumes();

        if (!musicSource.isPlaying)
            musicSource.Play();

        Racoon.GameLog.Log("Playing music: " + selectedClip.name + " | Volume: " + musicSource.volume);

    }

    // Sobrecargas por nombre (SfxId = posición en Sfx Library del prefab PF_MNG_AudioManager).
    public void PlaySFX(SfxId sfx) => PlaySFX((int)sfx);
    public void PlayChannel(string key, SfxId sfx, bool loop = false) => PlayChannel(key, (int)sfx, loop);
    public void PlaySFXRandomPitch(SfxId sfx, float minPitch = 0.95f, float maxPitch = 1.05f) =>
        PlaySFXRandomPitch((int)sfx, minPitch, maxPitch);
    public void PlaySFXAt(SfxId sfx, Vector3 position, float volume = 1f, float pitchVariation = 0.05f) =>
        PlaySFXAt((int)sfx, position, volume, pitchVariation);

    public void PlaySFX(int sfxToPlay)
    {
        CreateAudioSourcesIfNeeded();

        if (sfxSource == null) return;
        if (sfxLibrary == null || sfxLibrary.Length == 0) return;
        if (sfxToPlay < 0 || sfxToPlay >= sfxLibrary.Length) return;

        LoadAudioSettings();

        sfxSource.PlayOneShot(sfxLibrary[sfxToPlay], masterVolume * sfxVolume);
    }

    // ---------------- Canales: sonidos que se pueden cortar sin tocar los demás ----------------
    //
    // sfxSource es compartido y usa PlayOneShot: Stop() sobre él corta TODOS los SFX que estén sonando. Lo que haya
    // que poder parar (carga del puñetazo, mareo, despertador en bucle...) va en su propio canal con una clave.

    readonly System.Collections.Generic.Dictionary<string, AudioSource> channels = new();

    /// <summary>La instancia si existe, sin crear la de emergencia (para OnDestroy / despawn).</summary>
    public static AudioManager Current => instance;

    AudioSource GetChannel(string key)
    {
        if (channels.TryGetValue(key, out AudioSource source) && source != null)
            return source;

        GameObject channelObject = new GameObject("SFXChannel " + key);
        channelObject.transform.SetParent(transform);
        source = channelObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        if (sfxSource != null)
        {
            source.outputAudioMixerGroup = sfxSource.outputAudioMixerGroup;
            source.spatialBlend = sfxSource.spatialBlend;
        }
        channels[key] = source;
        return source;
    }

    /// <summary>
    /// Reproduce un SFX en el canal <paramref name="key"/> (se para con <see cref="StopChannel"/>). Si ese canal ya
    /// está sonando el mismo clip, no lo reinicia.
    /// </summary>
    public void PlayChannel(string key, int sfxToPlay, bool loop = false)
    {
        if (string.IsNullOrEmpty(key)) return;
        if (sfxLibrary == null || sfxToPlay < 0 || sfxToPlay >= sfxLibrary.Length) return;
        AudioClip clip = sfxLibrary[sfxToPlay];
        if (clip == null) return;

        LoadAudioSettings();
        AudioSource source = GetChannel(key);
        source.loop = loop;
        source.volume = masterVolume * sfxVolume;
        if (source.isPlaying && source.clip == clip) return;
        source.clip = clip;
        source.Play();
    }

    /// <summary>La fuente de un canal si existe (para sincronizar otras cosas con lo que suena, p. ej. la vibración).</summary>
    public AudioSource GetChannelSource(string key) =>
        !string.IsNullOrEmpty(key) && channels.TryGetValue(key, out AudioSource source) ? source : null;

    public void StopChannel(string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        if (channels.TryGetValue(key, out AudioSource source) && source != null && source.isPlaying)
            source.Stop();
    }

    // ---------------- Pools: tono aleatorio y sonidos en 3D ----------------
    //
    // PlayOneShot usa el pitch de la fuente MIENTRAS suena: cambiarlo y devolverlo en la misma línea (lo que hacía
    // PlaySFXRandomPitch) no varía nada. Cada sonido con tono propio o posición va en una fuente libre de un pool.

    const int PitchPoolSize = 6;
    const int SpatialPoolSize = 10;
    AudioSource[] pitchPool;
    AudioSource[] spatialPool;
    int pitchPoolNext, spatialPoolNext;
    AudioListener listener;

    AudioSource[] CreatePool(string name, int size, bool spatial)
    {
        var pool = new AudioSource[size];
        for (int i = 0; i < size; i++)
        {
            var go = new GameObject(name + " " + i);
            go.transform.SetParent(transform);
            AudioSource source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            if (sfxSource != null) source.outputAudioMixerGroup = sfxSource.outputAudioMixerGroup;
            if (spatial)
            {
                // Se oye bien cerca y se apaga a lo largo de una sala grande (cámara cenital, lejos del suelo).
                source.spatialBlend = 1f;
                source.rolloffMode = AudioRolloffMode.Linear;
                source.minDistance = 5f;
                source.maxDistance = 35f;
                source.dopplerLevel = 0f;
            }
            pool[i] = source;
        }
        return pool;
    }

    // Una fuente que no esté sonando; si todas suenan, la más antigua (round-robin).
    static AudioSource TakeFromPool(AudioSource[] pool, ref int next)
    {
        for (int i = 0; i < pool.Length; i++)
        {
            int index = (next + i) % pool.Length;
            if (pool[index] != null && !pool[index].isPlaying)
            {
                next = (index + 1) % pool.Length;
                return pool[index];
            }
        }
        AudioSource oldest = pool[next];
        next = (next + 1) % pool.Length;
        if (oldest != null) oldest.Stop();
        return oldest;
    }

    bool TryGetClip(int sfxToPlay, out AudioClip clip)
    {
        clip = null;
        if (sfxLibrary == null || sfxToPlay < 0 || sfxToPlay >= sfxLibrary.Length) return false;
        clip = sfxLibrary[sfxToPlay];
        return clip != null;
    }

    public void PlaySFXRandomPitch(int sfxToPlay, float minPitch = 0.95f, float maxPitch = 1.05f)
    {
        if (!TryGetClip(sfxToPlay, out AudioClip clip)) return;
        LoadAudioSettings();
        pitchPool ??= CreatePool("SFXPitch", PitchPoolSize, false);
        AudioSource source = TakeFromPool(pitchPool, ref pitchPoolNext);
        if (source == null) return;
        source.pitch = Random.Range(minPitch, maxPitch);
        source.volume = masterVolume * sfxVolume;
        source.PlayOneShot(clip, masterVolume * sfxVolume);
    }

    /// <summary>
    /// SFX en 3D en <paramref name="position"/>: lo que hacen los demás (golpes, dashes de rivales) se oye desde donde
    /// pasa y más flojo cuanto más lejos, en vez de sonar igual que lo tuyo o no sonar.
    /// </summary>
    public void PlaySFXAt(int sfxToPlay, Vector3 position, float volume = 1f, float pitchVariation = 0.05f)
    {
        if (!TryGetClip(sfxToPlay, out AudioClip clip)) return;
        LoadAudioSettings();
        spatialPool ??= CreatePool("SFX3D", SpatialPoolSize, true);
        AudioSource source = TakeFromPool(spatialPool, ref spatialPoolNext);
        if (source == null) return;
        // El listener va en la cámara, muy por encima del suelo: se pone el sonido a su altura para que solo cuente
        // la distancia en el plano (si no, hasta lo que pasa justo debajo sonaría a medio volumen).
        if (listener == null || !listener.isActiveAndEnabled) listener = FindAnyObjectByType<AudioListener>();
        if (listener != null) position.y = listener.transform.position.y;
        source.transform.position = position;
        source.pitch = 1f + Random.Range(-pitchVariation, pitchVariation);
        source.volume = masterVolume * sfxVolume;
        source.PlayOneShot(clip, Mathf.Clamp01(volume) * masterVolume * sfxVolume);
    }

    public void SetMasterVolume(float value)
    {
        masterVolume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat("MasterVolume", masterVolume);
        PlayerPrefs.Save();

        ApplyVolumes();
    }

    public void SetMusicVolume(float value)
    {
        musicVolume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat("MusicVolume", musicVolume);
        PlayerPrefs.Save();

        ApplyVolumes();
    }

    public void SetSFXVolume(float value)
    {
        sfxVolume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat("SFXVolume", sfxVolume);
        PlayerPrefs.Save();

        ApplyVolumes();
    }

    public float GetMasterVolume()
    {
        LoadAudioSettings();
        return masterVolume;
    }

    public float GetMusicVolume()
    {
        LoadAudioSettings();
        return musicVolume;
    }

    public float GetSFXVolume()
    {
        LoadAudioSettings();
        return sfxVolume;
    }

    public void SetMusicFadeMultiplier(float value)
    {
        musicFadeMultiplier = Mathf.Clamp01(value);
        ApplyVolumes();
    }

    public void ResetMusicFadeMultiplier()
    {
        musicFadeMultiplier = 1f;
        ApplyVolumes();
    }

    public void RefreshAudioVolumes()
    {
        LoadAudioSettings();
        ApplyVolumes();
    }

    public void ApplyVolumes()
    {
        CreateAudioSourcesIfNeeded();

        if (musicSource != null)
            musicSource.volume = masterVolume * musicVolume * musicFadeMultiplier;

        if (sfxSource != null)
            sfxSource.volume = masterVolume * sfxVolume;

        foreach (AudioSource channel in channels.Values)
            if (channel != null) channel.volume = masterVolume * sfxVolume;
    }

    private void LoadAudioSettings()
    {
        masterVolume = PlayerPrefs.GetFloat("MasterVolume", 1f);
        musicVolume = PlayerPrefs.GetFloat("MusicVolume", 0.3f);
        sfxVolume = PlayerPrefs.GetFloat("SFXVolume", 1f);
    }

    public void StopMusic()
    {
        if (musicSource != null)
            musicSource.Stop();
    }

    public void PauseMusic()
    {
        if (musicSource != null)
            musicSource.Pause();
    }

    public void UnPauseMusic()
    {
        if (musicSource != null)
            musicSource.UnPause();
    }
}