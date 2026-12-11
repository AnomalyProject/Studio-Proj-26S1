using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Background slideshow for the credits (a Ken Burns effect): each sprite is shown slightly zoomed in,
/// pans slowly sideways, fades out, and the next one fades in. The sprites loop in list order.
/// Sits on the "Slideshow" object, which is the parent of the slide Image.
/// </summary>
public class CreditsSlideshow : MonoBehaviour
{
    [Header("Slides")]
    [SerializeField, Tooltip("Any number of sprites. They play in list order and start over after the last one.")]
    private List<Sprite> slides = new();
    [SerializeField] private Image slideImage;
    [SerializeField] private AspectRatioFitter slideFitter;

    [Header("Animation")]
    [SerializeField, Min(1f), Tooltip("Seconds each slide stays on screen, fades included.")]
    private float slideDuration = 18f;
    [SerializeField, Min(0.1f), Tooltip("Seconds of fade in at the start and fade out at the end of each slide.")]
    private float fadeDuration = 1.5f;
    [SerializeField, Range(1f, 1.5f), Tooltip("How much the slide is zoomed in. More zoom gives a longer pan.")]
    private float zoom = 1.15f;

    // the AspectRatioFitter drives the Image's own position, so we pan and zoom this parent instead
    private RectTransform frame;

    private void Awake()
    {
        frame = (RectTransform)transform;
    }

    private void Start()
    {
        // an empty slot in the list has no size to fit or pan, so drop it instead of stopping the slideshow
        slides.RemoveAll(slide => slide == null);

        if (slides.Count == 0 || slideImage == null || slideFitter == null)
        {
            // an Image without a sprite draws a white box, so hide it and let the black background show
            if (slideImage != null) slideImage.enabled = false;
            Debug.LogWarning("[CreditsSlideshow] No slides or slide Image assigned. The background stays black.");
            return;
        }

        StartCoroutine(PlaySlides());
    }

    private IEnumerator PlaySlides()
    {
        int index = 0;
        bool moveRight = true;

        while (true)
        {
            ShowSlide(slides[index]);
            yield return AnimateSlide(moveRight);

            index = (index + 1) % slides.Count;
            // alternate the direction so consecutive slides don't all drift the same way
            moveRight = !moveRight;
        }
    }

    private void ShowSlide(Sprite sprite)
    {
        slideImage.sprite = sprite;
        // cover the screen with the sprite's own proportions, so screenshots never stretch on 16:10 or ultrawide
        slideFitter.aspectRatio = sprite.rect.width / sprite.rect.height;
        frame.localScale = new Vector3(zoom, zoom, 1f);
    }

    private IEnumerator AnimateSlide(bool moveRight)
    {
        float elapsed = 0f;

        while (elapsed < slideDuration)
        {
            elapsed += Time.deltaTime;

            // the furthest the slide can move before its edge shows; recalculated every frame
            // so a window resize mid-slide never reveals a gap
            float maxOffset = (slideImage.rectTransform.rect.width * zoom - frame.rect.width) * 0.5f;
            float x = Mathf.Lerp(-maxOffset, maxOffset, elapsed / slideDuration);
            frame.anchoredPosition = new Vector2(moveRight ? x : -x, 0f);

            // fade in at the start and out at the end; the two ramps meet at full opacity in the middle
            float fadeIn = elapsed / fadeDuration;
            float fadeOut = (slideDuration - elapsed) / fadeDuration;
            SetAlpha(Mathf.Clamp01(Mathf.Min(fadeIn, fadeOut)));

            yield return null;
        }
    }

    private void SetAlpha(float alpha)
    {
        Color color = slideImage.color;
        color.a = alpha;
        slideImage.color = color;
    }
}
