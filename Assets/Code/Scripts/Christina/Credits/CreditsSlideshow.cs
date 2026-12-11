using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Background slideshow for the credits (a Ken Burns effect): each sprite is shown once, slightly zoomed in,
/// pans slowly sideways, fades out, and the next one fades in. The credits time the slides don't use stays black,
/// half before the first slide and half after the last one.
/// Sits on the "Slideshow" object, which is the parent of the slide Image. CreditsController starts it.
/// </summary>
public class CreditsSlideshow : MonoBehaviour
{
    [Serializable]
    private class Slide
    {
        [SerializeField] private Sprite sprite;
        [SerializeField, Min(1f), Tooltip("Seconds this slide stays on screen, fades included.")]
        private float duration = 20f;

        public Sprite Sprite => sprite;
        public float Duration => duration;
    }

    [Header("Slides")]
    [SerializeField, Tooltip("Each slide is shown once, in list order. The credits time they don't use is black, half before the first slide and half after the last.")]
    private List<Slide> slides = new();
    [SerializeField] private Image slideImage;
    [SerializeField] private AspectRatioFitter slideFitter;

    [Header("Animation")]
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

    /// <summary>
    /// Shows each slide once within the credits' length, with black before the first slide and after the last.
    /// </summary>
    public void Play(float creditsDuration)
    {
        // an empty slot has no size to fit or pan, so drop it instead of stopping the slideshow
        slides.RemoveAll(slide => slide.Sprite == null);

        if (slides.Count == 0 || slideImage == null || slideFitter == null)
        {
            // an Image without a sprite draws a white box, so hide it and let the black background show
            if (slideImage != null) slideImage.enabled = false;
            Debug.LogWarning("[CreditsSlideshow] No slides or slide Image assigned. The background stays black.");
            return;
        }

        StartCoroutine(PlaySlides(creditsDuration));
    }

    private IEnumerator PlaySlides(float creditsDuration)
    {
        float slidesDuration = slides.Sum(slide => slide.Duration);
        if (slidesDuration > creditsDuration)
        {
            Debug.LogWarning($"[CreditsSlideshow] The slides need {slidesDuration} s but the credits last {creditsDuration} s, so the last ones won't be shown.");
        }

        // the time the slides don't use is black, split evenly between the start and the end
        SetAlpha(0f);
        yield return new WaitForSeconds(Mathf.Max(0f, creditsDuration - slidesDuration) / 2f);

        bool moveRight = true;
        foreach (Slide slide in slides)
        {
            ShowSlide(slide.Sprite);
            yield return AnimateSlide(slide.Duration, moveRight);
            // alternate the direction so consecutive slides don't all drift the same way
            moveRight = !moveRight;
        }
        // the last slide ends faded out, so the rest of the credits stays black
    }

    private void ShowSlide(Sprite sprite)
    {
        slideImage.sprite = sprite;
        // cover the screen with the sprite's own proportions, so screenshots never stretch on 16:10 or ultrawide
        slideFitter.aspectRatio = sprite.rect.width / sprite.rect.height;
        frame.localScale = new Vector3(zoom, zoom, 1f);
    }

    private IEnumerator AnimateSlide(float duration, bool moveRight)
    {
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;

            // the furthest the slide can move before its edge shows; recalculated every frame
            // so a window resize mid-slide never reveals a gap
            float maxOffset = (slideImage.rectTransform.rect.width * zoom - frame.rect.width) * 0.5f;
            float x = Mathf.Lerp(-maxOffset, maxOffset, elapsed / duration);
            frame.anchoredPosition = new Vector2(moveRight ? x : -x, 0f);

            // fade in at the start and out at the end; the two ramps meet at full opacity in the middle
            float fadeIn = elapsed / fadeDuration;
            float fadeOut = (duration - elapsed) / fadeDuration;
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
