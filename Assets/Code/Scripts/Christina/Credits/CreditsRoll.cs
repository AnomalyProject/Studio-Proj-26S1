using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Builds the credits column from a CreditsData asset and scrolls it upwards, like classic film credits.
/// Sits on the full-screen "Roll" object, which also holds the RectMask2D.
/// </summary>
public class CreditsRoll : MonoBehaviour
{
    [Header("Content")]
    [SerializeField] private CreditsData creditsData;
    [SerializeField] private RectTransform content;

    [Header("Line Prefabs")]
    [SerializeField] private TMP_Text titlePrefab;
    [SerializeField] private TMP_Text headingPrefab;
    [SerializeField] private TMP_Text subheadingPrefab;
    [SerializeField] private TMP_Text rolePrefab;
    [SerializeField] private TMP_Text namePrefab;

    [Header("Timing")]
    // a total time instead of a speed: the credits keep ending with the music even when lines are added
    [SerializeField, Min(1f), Tooltip("Seconds from the first line entering to the last line leaving. Match it to the music length.")]
    private float scrollDuration = 300f;

    private RectTransform viewport;

    /// <summary>
    /// Seconds from the first line entering to the last line leaving.
    /// </summary>
    public float Duration => scrollDuration;

    private void Awake()
    {
        viewport = (RectTransform)transform;
    }

    /// <summary>
    /// Builds the column and scrolls it until the last line has left the top of the screen.
    /// </summary>
    public IEnumerator Play()
    {
        if (creditsData == null || content == null || !HasAllPrefabs())
        {
            Debug.LogError("[CreditsRoll] Credits data, content or a line prefab is missing. Check the Inspector.");
            yield break;
        }

        BuildLines();

        // the column starts just below the screen, so it has to travel its own height plus the screen's
        float distance = content.rect.height + viewport.rect.height;
        float elapsed = 0f;

        // scaled time is capped per frame (Time.maximumDeltaTime), so a slow first frame
        // right after the scene loads can't make the roll jump ahead
        while (elapsed < scrollDuration)
        {
            elapsed += Time.deltaTime;
            content.anchoredPosition = new Vector2(0f, Mathf.Lerp(0f, distance, elapsed / scrollDuration));
            yield return null;
        }
    }

    private void BuildLines()
    {
        // pin the column to the bottom edge of the screen with its pivot on its own top edge,
        // so y = 0 means "just below the screen" no matter how the scene was set up
        content.anchorMin = new Vector2(0f, 0f);
        content.anchorMax = new Vector2(1f, 0f);
        content.pivot = new Vector2(0.5f, 1f);
        content.anchoredPosition = Vector2.zero;

        foreach (CreditsLine line in creditsData.Lines)
        {
            TMP_Text label = Instantiate(GetPrefab(line.Style), content);
            label.text = line.Text;
        }

        // the layout normally updates at the end of the frame, but we need the column's final height right now
        LayoutRebuilder.ForceRebuildLayoutImmediate(content);
    }

    private TMP_Text GetPrefab(CreditsLineStyle style) => style switch
    {
        CreditsLineStyle.Title      => titlePrefab,
        CreditsLineStyle.Heading    => headingPrefab,
        CreditsLineStyle.Subheading => subheadingPrefab,
        CreditsLineStyle.Role       => rolePrefab,
        _                           => namePrefab,
    };

    private bool HasAllPrefabs() => titlePrefab && headingPrefab && subheadingPrefab && rolePrefab && namePrefab;
}
