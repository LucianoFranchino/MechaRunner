using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

/// <summary>
/// Revivir con anuncio rewarded (simulado en el Editor) y regla de frecuencia del intersticial.
/// Usan un guardado temporal propio (TestSaveIsolation).
/// </summary>
public class ReviveAdsTests
{
    [SetUp]
    public void Begin()
    {
        TestSaveIsolation.Begin();
        AdsService.EditorSimulation = true;
    }

    [TearDown]
    public void End()
    {
        AdsService.EditorSimulation = false;
        TestSaveIsolation.End();
        Time.timeScale = 1f;
    }

    private static IEnumerator LoadLab()
    {
        TestScenes.Load("GameLab");
        yield return null;
        yield return null;
        Object.FindFirstObjectByType<LevelDirector>().enabled = false;
        foreach (var po in Object.FindObjectsByType<PooledObject>(FindObjectsSortMode.None))
            if (po.gameObject.activeInHierarchy && po.SourcePrefab != null) po.Despawn();
    }

    private static Transform Canvas => GameObject.Find("Canvas").transform;
    private static GameObject Prompt => Canvas.Find("RevivePrompt").gameObject;
    private static GameObject Results => Canvas.Find("GameOver").gameObject;
    private static PlayerHealth Health => Object.FindFirstObjectByType<PlayerHealth>();
    private static float GroundTop => GameObject.Find("_plat").GetComponent<Collider2D>().bounds.max.y;

    private static IEnumerator WaitFor(System.Func<bool> condition, float timeout, string what)
    {
        float end = Time.realtimeSinceStartup + timeout;
        while (!condition())
        {
            if (Time.realtimeSinceStartup > end) Assert.Fail("Timeout esperando: " + what);
            yield return null;
        }
    }

    private static IEnumerator DieAndWaitForPrompt()
    {
        Health.Death();
        Assert.IsTrue(GameManager.IsGameOver);
        Assert.IsTrue(Prompt.activeSelf, "No se ofreció revivir");
        Assert.IsFalse(Results.activeSelf, "Los resultados no deben aparecer mientras se ofrece revivir");
        yield return WaitFor(() => Prompt.GetComponent<CanvasGroup>().interactable, 2f, "botones de revivir");
    }

    private static void Press(string button) => Prompt.transform.Find(button).GetComponent<Button>().onClick.Invoke();

    [UnityTest]
    public IEnumerator Revivir_ConAnuncioVuelveAJugarConGracia()
    {
        yield return LoadLab();
        ScoreManager.instance.scoreCount = 321f;
        yield return DieAndWaitForPrompt();

        Press("ReviveButton");
        yield return WaitFor(() => GameManager.IsPlaying, 2f, "volver a jugar");

        Assert.IsFalse(Health.IsDead);
        Assert.IsTrue(Health.InReviveGrace, "Al revivir tiene que tener unos segundos de gracia");
        Assert.AreEqual(1f, Time.timeScale);
        Assert.AreEqual(1, GameManager.Instance.RevivesUsed);
        Assert.IsFalse(Prompt.activeSelf);
        Assert.IsFalse(Results.activeSelf);
        Assert.GreaterOrEqual(ScoreManager.instance.scoreCount, 321f, "El puntaje sigue desde donde estaba");
        Assert.IsTrue(Canvas.Find("Controls").gameObject.activeSelf, "Vuelven los controles táctiles");

        // Durante la gracia no recibe daño
        Health.PlayerDamage(999);
        Assert.IsFalse(Health.IsDead);
    }

    [UnityTest]
    public IEnumerator Revivir_NoGraciasMuestraLosResultados()
    {
        yield return LoadLab();
        yield return DieAndWaitForPrompt();

        Press("SkipButton");
        Assert.IsFalse(Prompt.activeSelf);
        Assert.IsTrue(Results.activeSelf, "NO THANKS tiene que llevar a los resultados");
        Assert.IsTrue(GameManager.IsGameOver);
        Assert.AreEqual(0, GameManager.Instance.RevivesUsed);
    }

    [UnityTest]
    public IEnumerator Revivir_SiSeAcabaElTiempoSiguenLosResultados()
    {
        yield return LoadLab();
        yield return DieAndWaitForPrompt();
        yield return WaitFor(() => Results.activeSelf, 8f, "resultados tras la cuenta regresiva");
        Assert.IsFalse(Prompt.activeSelf);
    }

    [UnityTest]
    public IEnumerator Revivir_MaximoDosVecesPorPartida()
    {
        yield return LoadLab();
        for (int i = 0; i < GameManager.MaxRevives; i++)
        {
            yield return DieAndWaitForPrompt();
            Press("ReviveButton");
            yield return WaitFor(() => GameManager.IsPlaying, 2f, "volver a jugar");
            yield return null;
        }
        Assert.AreEqual(GameManager.MaxRevives, GameManager.Instance.RevivesUsed);

        Health.Death();
        Assert.IsFalse(Prompt.activeSelf, "Ya no quedan revividas: no se ofrece");
        Assert.IsTrue(Results.activeSelf);
    }

    [UnityTest]
    public IEnumerator Revivir_SinAnuncioCargadoVaDirectoALosResultados()
    {
        AdsService.EditorSimulation = false;
        yield return LoadLab();
        Health.Death();
        Assert.IsFalse(Prompt.activeSelf);
        Assert.IsTrue(Results.activeSelf);
    }

    [UnityTest]
    public IEnumerator Revivir_TrasCaerEnUnHuecoVuelveSobreElPiso()
    {
        yield return LoadLab();
        // Simula haber caído: el Robot muy por debajo del piso
        var body = Health.transform;
        body.position = new Vector3(body.position.x, GroundTop - 3f, body.position.z);
        Physics2D.SyncTransforms();
        yield return WaitFor(() => GameManager.IsGameOver, 2f, "muerte por caída");
        yield return WaitFor(() => Prompt.GetComponent<CanvasGroup>().interactable, 2f, "botones de revivir");

        Press("ReviveButton");
        yield return WaitFor(() => GameManager.IsPlaying, 2f, "volver a jugar");
        for (int i = 0; i < 30; i++) yield return null;

        var feet = Health.GetComponent<Collider2D>().bounds.min.y;
        Assert.Greater(feet, GroundTop - 0.2f, "Tiene que volver parado sobre el piso");
        Assert.IsTrue(GameManager.IsPlaying, "No debe volver a caerse");
    }

    [Test]
    public void Intersticial_FrecuenciaRespetaPartidasYTiempos()
    {
        float gap = AdsService.MinSecondsBetweenAds, launch = AdsService.MinSecondsAfterLaunch;
        int runs = AdsService.RunsBetweenInterstitials;

        Assert.IsTrue(AdsService.InterstitialDue(runs, gap, launch));
        Assert.IsFalse(AdsService.InterstitialDue(runs - 1, gap, launch), "Muy pocas partidas desde el último");
        Assert.IsFalse(AdsService.InterstitialDue(runs, gap - 1f, launch), "Muy poco tiempo desde el último anuncio");
        Assert.IsFalse(AdsService.InterstitialDue(runs, gap, launch - 1f), "Recién abierto el juego");
        Assert.IsTrue(AdsService.InterstitialDue(runs, float.PositiveInfinity, launch), "Primera vez en la sesión");
    }
}
