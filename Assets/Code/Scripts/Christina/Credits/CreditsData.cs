using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// All the lines of the credits, in the order they roll.
/// The look of each style lives in its prefab on CreditsRoll, so this asset only holds text.
/// </summary>
[CreateAssetMenu(menuName = "Credits/Credits Data", fileName = "CreditsData")]
public class CreditsData : ScriptableObject
{
    [SerializeField] private List<CreditsLine> lines = new();

    public IReadOnlyList<CreditsLine> Lines => lines;
}

public enum CreditsLineStyle
{
    Title,
    Heading,
    Subheading,
    Role,
    Name
}

[Serializable]
public class CreditsLine
{
    // text comes first on purpose: when a class's first field is a string, the Inspector uses it
    // as the row label, so the list shows the actual credits instead of "Element 0, 1, 2..."
    [SerializeField] private string text;
    [SerializeField] private CreditsLineStyle style;

    public string Text => text;
    public CreditsLineStyle Style => style;
}
