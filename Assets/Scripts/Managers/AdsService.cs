using System;
using System.Collections;
using System.Collections.Generic;
using GoogleMobileAds.Api;
using GoogleMobileAds.Ump.Api;
using UnityEngine;

/// <summary>
/// Publicidad con AdMob: consentimiento (UMP, el formulario de Google para Europa), inicio del SDK y un
/// intersticial y un rewarded siempre precargados. Se crea solo al arrancar (sin objeto en las escenas)
/// y vive entre escenas.
/// En builds de desarrollo usa las unidades de prueba de Google: nunca se muestran anuncios reales a quien
/// desarrolla (hacer clic en anuncios propios puede suspender la cuenta de AdMob).
/// En el Editor no carga nada: simula los anuncios (rewarded disponible y recompensa inmediata) para poder
/// probar el flujo de revivir; los tests lo apagan con EditorSimulation.
/// </summary>
public class AdsService : MonoBehaviour
{
    // Unidades de MechaRunner (solo builds de release)
    private const string InterstitialUnit = "ca-app-pub-4481060876945068/8067803999";
    private const string RewardedUnit = "ca-app-pub-4481060876945068/4221872411";
    // Unidades de prueba oficiales de Google (builds de desarrollo)
    private const string TestInterstitialUnit = "ca-app-pub-3940256099942544/1033173712";
    private const string TestRewardedUnit = "ca-app-pub-3940256099942544/5224354917";

    /// <summary>Partidas terminadas entre un intersticial y el siguiente.</summary>
    public const int RunsBetweenInterstitials = 2;
    /// <summary>Segundos mínimos entre anuncios a pantalla completa (intersticial o rewarded).</summary>
    public const float MinSecondsBetweenAds = 120f;
    /// <summary>Sin intersticiales en los primeros segundos de la sesión.</summary>
    public const float MinSecondsAfterLaunch = 90f;

    /// <summary>Editor: anuncios simulados. Los tests lo ponen en false para no tener anuncios en el medio.</summary>
    public static bool EditorSimulation = true;

    private static AdsService instance;
    private static int runsSinceInterstitial;
    private static float lastFullScreenAdTime = float.NegativeInfinity;

    private readonly Queue<Action> mainThread = new();
    private InterstitialAd interstitial;
    private RewardedAd rewarded;
    private bool sdkStarted, loadingInterstitial, loadingRewarded, showing;
    private int interstitialRetries, rewardedRetries;

    /// <summary>Hay un anuncio a pantalla completa abierto.</summary>
    public static bool Showing => instance != null && instance.showing;

    /// <summary>Hay un rewarded listo para mostrar.</summary>
    public static bool RewardedReady
    {
        get
        {
#if UNITY_EDITOR
            return EditorSimulation;
#else
            return instance != null && instance.rewarded != null && instance.rewarded.CanShowAd();
#endif
        }
    }

    /// <summary>Regla de frecuencia del intersticial (pura, para tests).</summary>
    public static bool InterstitialDue(int runsSinceLast, float secondsSinceLastAd, float secondsSinceLaunch)
        => runsSinceLast >= RunsBetweenInterstitials
           && secondsSinceLastAd >= MinSecondsBetweenAds
           && secondsSinceLaunch >= MinSecondsAfterLaunch;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        instance = null;
        runsSinceInterstitial = 0;
        lastFullScreenAdTime = float.NegativeInfinity;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (instance != null) return;
        var go = new GameObject("AdsService");
        DontDestroyOnLoad(go);
        instance = go.AddComponent<AdsService>();
    }

    private void Start()
    {
#if !UNITY_EDITOR
        RequestConsentAndStart();
#endif
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
        interstitial?.Destroy();
        rewarded?.Destroy();
    }

    // Los callbacks del SDK pueden llegar desde otro hilo: se ejecutan acá, en el hilo de Unity
    private void Post(Action action)
    {
        lock (mainThread) mainThread.Enqueue(action);
    }

    private void Update()
    {
        if (mainThread.Count == 0) return;
        lock (mainThread)
        {
            while (mainThread.Count > 0) mainThread.Dequeue()?.Invoke();
        }
    }

    // ------------------------------------------------------------------ consentimiento e inicio

    private void RequestConsentAndStart()
    {
        // Si ya hubo consentimiento en una sesión anterior se puede empezar sin esperar la actualización
        Log("consentimiento previo: canRequestAds=" + ConsentInformation.CanRequestAds());
        if (ConsentInformation.CanRequestAds()) StartSdk();

        ConsentInformation.Update(new ConsentRequestParameters(), updateError => Post(() =>
        {
            if (updateError != null) Debug.LogWarning("UMP: " + updateError.Message);
            ConsentForm.LoadAndShowConsentFormIfRequired(formError => Post(() =>
            {
                if (formError != null) Debug.LogWarning("UMP: " + formError.Message);
                Log("consentimiento: status=" + ConsentInformation.ConsentStatus + " canRequestAds=" + ConsentInformation.CanRequestAds());
                if (ConsentInformation.CanRequestAds()) StartSdk();
            }));
        }));
    }

    private void StartSdk()
    {
        if (sdkStarted) return;
        sdkStarted = true;
        Log("iniciando SDK");
        MobileAds.Initialize(_ => Post(() =>
        {
            Log("SDK iniciado");
            LoadInterstitial();
            LoadRewarded();
        }));
    }

    /// <summary>La política de privacidad pide un botón para volver a abrir el formulario (solo si aplica).</summary>
    public static bool PrivacyOptionsRequired
    {
        get
        {
#if UNITY_EDITOR
            return false;
#else
            return ConsentInformation.PrivacyOptionsRequirementStatus == PrivacyOptionsRequirementStatus.Required;
#endif
        }
    }

    public static void ShowPrivacyOptions()
    {
#if !UNITY_EDITOR
        ConsentForm.ShowPrivacyOptionsForm(error =>
        {
            if (error != null) Debug.LogWarning("UMP: " + error.Message);
        });
#endif
    }

    // ------------------------------------------------------------------ carga

    // Diagnóstico solo en builds de desarrollo (logcat, etiqueta Unity)
    private static void Log(string message)
    {
        if (Debug.isDebugBuild) Debug.Log("[Ads] " + message);
    }

    private static string Unit(string real, string test) => Debug.isDebugBuild ? test : real;

    private void LoadInterstitial()
    {
        if (loadingInterstitial || (interstitial != null && interstitial.CanShowAd())) return;
        loadingInterstitial = true;
        InterstitialAd.Load(Unit(InterstitialUnit, TestInterstitialUnit), new AdRequest(), (ad, error) => Post(() =>
        {
            loadingInterstitial = false;
            if (error != null || ad == null)
            {
                Debug.LogWarning("Intersticial no cargó: " + error?.GetMessage());
                StartCoroutine(Retry(++interstitialRetries, LoadInterstitial));
                return;
            }
            Log("intersticial cargado");
            interstitialRetries = 0;
            interstitial?.Destroy();
            interstitial = ad;
        }));
    }

    private void LoadRewarded()
    {
        if (loadingRewarded || (rewarded != null && rewarded.CanShowAd())) return;
        loadingRewarded = true;
        RewardedAd.Load(Unit(RewardedUnit, TestRewardedUnit), new AdRequest(), (ad, error) => Post(() =>
        {
            loadingRewarded = false;
            if (error != null || ad == null)
            {
                Debug.LogWarning("Rewarded no cargó: " + error?.GetMessage());
                StartCoroutine(Retry(++rewardedRetries, LoadRewarded));
                return;
            }
            Log("rewarded cargado");
            rewardedRetries = 0;
            rewarded?.Destroy();
            rewarded = ad;
        }));
    }

    private static IEnumerator AfterDelay(float seconds, Action action)
    {
        yield return new WaitForSecondsRealtime(seconds);
        action();
    }

    // Reintento con espera creciente (5, 10, 20, 40, 60 s...) para no insistir sin conexión
    private static IEnumerator Retry(int attempt, Action load)
    {
        yield return new WaitForSecondsRealtime(Mathf.Min(60f, 5f * Mathf.Pow(2f, attempt - 1)));
        load();
    }

    // ------------------------------------------------------------------ mostrar

    /// <summary>
    /// Fin de una partida (al salir de ella: reintentar o ir al menú). Muestra un intersticial si
    /// corresponde por frecuencia y hay uno cargado; <paramref name="then"/> se llama siempre, al cerrarse
    /// el anuncio o enseguida si no se muestra.
    /// </summary>
    public static void RunFinished(Action then)
    {
        runsSinceInterstitial++;
        float now = Time.realtimeSinceStartup;
        bool due = InterstitialDue(runsSinceInterstitial, now - lastFullScreenAdTime, now);

#if UNITY_EDITOR
        then?.Invoke();
#else
        if (!due || instance == null || instance.showing || instance.interstitial == null || !instance.interstitial.CanShowAd())
        {
            then?.Invoke();
            return;
        }
        instance.ShowInterstitial(then);
#endif
    }

    private void ShowInterstitial(Action then)
    {
        var ad = interstitial;
        interstitial = null;
        showing = true;
        bool done = false;
        void Finish()
        {
            if (done) return;
            done = true;
            showing = false;
            lastFullScreenAdTime = Time.realtimeSinceStartup;
            ad.Destroy();
            LoadInterstitial();
            then?.Invoke();
        }
        ad.OnAdFullScreenContentClosed += () => Post(Finish);
        ad.OnAdFullScreenContentFailed += _ => Post(Finish);
        runsSinceInterstitial = 0;
        FirebaseService.LogEvent("interstitial_shown");
        ad.Show();
    }

    /// <summary>
    /// Muestra el rewarded. <paramref name="finished"/> recibe true si el jugador lo vio hasta ganarse la
    /// recompensa (se llama una sola vez, al cerrarse el anuncio).
    /// </summary>
    public static void ShowRewarded(string placement, Action<bool> finished)
    {
#if UNITY_EDITOR
        if (instance != null) instance.StartCoroutine(SimulatedReward(finished));
        else finished?.Invoke(EditorSimulation);
#else
        if (instance == null || instance.showing || instance.rewarded == null || !instance.rewarded.CanShowAd())
        {
            finished?.Invoke(false);
            return;
        }
        instance.ShowRewardedNow(placement, finished);
#endif
    }

#if UNITY_EDITOR
    private static IEnumerator SimulatedReward(Action<bool> finished)
    {
        yield return new WaitForSecondsRealtime(0.3f);
        finished?.Invoke(EditorSimulation);
    }
#endif

    private void ShowRewardedNow(string placement, Action<bool> finished)
    {
        var ad = rewarded;
        rewarded = null;
        showing = true;
        bool earned = false, done = false;
        void Finish()
        {
            if (done) return;
            done = true;
            showing = false;
            lastFullScreenAdTime = Time.realtimeSinceStartup;
            ad.Destroy();
            LoadRewarded();
            if (earned) FirebaseService.LogEvent("rewarded_earned", "placement", placement);
            finished?.Invoke(earned);
        }
        // La recompensa puede avisarse apenas después del cierre: se espera un instante antes de decidir
        ad.OnAdFullScreenContentClosed += () => Post(() => StartCoroutine(AfterDelay(0.25f, Finish)));
        ad.OnAdFullScreenContentFailed += _ => Post(Finish);
        ad.Show(_ => Post(() => earned = true));
    }
}
