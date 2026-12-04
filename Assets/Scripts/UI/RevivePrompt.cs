using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// "CONTINUE?": al morir, antes de los resultados, ofrece revivir viendo un anuncio rewarded (hasta
/// GameManager.MaxRevives por partida). Tiene una cuenta regresiva; si se acaba, se toca NO THANKS o el
/// anuncio no se completa, siguen los resultados de siempre. Solo aparece si hay un anuncio cargado.
/// Corre con tiempo sin escala (el Game Over congela el juego).
/// </summary>
public class RevivePrompt : MonoBehaviour
{
    [SerializeField] private CanvasGroup group;
    [SerializeField] private RectTransform card;
    [SerializeField] private TMP_Text timerText;
    [Tooltip("Barra que se vacía con la cuenta regresiva (Image en modo Filled).")]
    [SerializeField] private Image timerBar;
    [SerializeField] private Button reviveButton;
    [SerializeField] private Button skipButton;

    [SerializeField] private float offerSeconds = 5f;
    [Tooltip("Pausa breve tras la muerte antes de mostrar la oferta.")]
    [SerializeField] private float appearDelay = 0.35f;

    private static RevivePrompt instance;
    private Action declined;
    private bool decided;
    private int shownSeconds = -1;

    private void Awake()
    {
        instance = this;
        reviveButton.onClick.AddListener(OnRevive);
        skipButton.onClick.AddListener(Decline);
        // La escena arranca con el panel activo para registrarse; queda oculto hasta que se ofrezca
        gameObject.SetActive(false);
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    /// <summary>
    /// Ofrece revivir si corresponde (quedan revividas y hay un anuncio listo). Devuelve false si no se
    /// ofrece; si se ofrece, <paramref name="onDeclined"/> se llama cuando el jugador no revive.
    /// </summary>
    public static bool TryOffer(Action onDeclined)
    {
        var gm = GameManager.Instance;
        if (instance == null || gm == null || !gm.CanRevive || !AdsService.RewardedReady)
        {
            if (Debug.isDebugBuild)
                Debug.Log("[Ads] revivir no se ofrece: panel=" + (instance != null) + " canRevive=" + (gm != null && gm.CanRevive) + " rewardedReady=" + AdsService.RewardedReady);
            return false;
        }
        instance.Open(gm, onDeclined);
        return true;
    }

    private void Open(GameManager gm, Action onDeclined)
    {
        declined = onDeclined;
        decided = false;
        shownSeconds = -1;
        gameObject.SetActive(true);
        StartCoroutine(Countdown());
    }

    private IEnumerator Countdown()
    {
        SetInteractive(false);
        group.alpha = 0f;
        timerBar.fillAmount = 1f;
        timerText.SetText("{0}", Mathf.CeilToInt(offerSeconds));
        for (float t = 0f; t < appearDelay; t += Time.unscaledDeltaTime) yield return null;

        // Entrada: fundido y salto de la tarjeta
        for (float t = 0f; t < 0.22f; t += Time.unscaledDeltaTime)
        {
            float k = t / 0.22f;
            group.alpha = k;
            card.localScale = Vector3.one * Mathf.LerpUnclamped(0.5f, 1f, EaseOutBack(k));
            yield return null;
        }
        group.alpha = 1f;
        card.localScale = Vector3.one;
        SetInteractive(true);

        for (float t = 0f; t < offerSeconds; t += Time.unscaledDeltaTime)
        {
            float remaining = offerSeconds - t;
            timerBar.fillAmount = remaining / offerSeconds;
            int seconds = Mathf.CeilToInt(remaining);
            if (seconds != shownSeconds)
            {
                shownSeconds = seconds;
                timerText.SetText("{0}", seconds);
            }
            yield return null;
        }
        Decline();
    }

    private void OnRevive()
    {
        if (decided) return;
        decided = true;
        StopAllCoroutines();
        SetInteractive(false);
        AdsService.ShowRewarded("revive", earned =>
        {
            var gm = GameManager.Instance;
            if (earned && gm != null && gm.CanRevive)
            {
                gameObject.SetActive(false);
                gm.Revive();
            }
            else Finish();
        });
    }

    private void Decline()
    {
        if (decided) return;
        decided = true;
        Finish();
    }

    private void Finish()
    {
        StopAllCoroutines();
        gameObject.SetActive(false);
        var callback = declined;
        declined = null;
        callback?.Invoke();
    }

    private void SetInteractive(bool value)
    {
        group.interactable = value;
        group.blocksRaycasts = true; // mientras está abierto no se toca lo de atrás
    }

    private static float EaseOutBack(float k)
    {
        const float o = 2.2f;
        k = Mathf.Clamp01(k) - 1f;
        return 1f + (o + 1f) * k * k * k + o * k * k;
    }
}
