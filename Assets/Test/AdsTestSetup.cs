using NUnit.Framework;

/// <summary>
/// Para toda la suite: sin anuncios simulados, así al morir se va directo a los resultados como siempre.
/// Los tests de revivir los activan en su propio SetUp.
/// </summary>
[SetUpFixture]
public class AdsTestSetup
{
    [OneTimeSetUp]
    public void DisableSimulatedAds() => AdsService.EditorSimulation = false;

    [OneTimeTearDown]
    public void RestoreSimulatedAds() => AdsService.EditorSimulation = true;
}
