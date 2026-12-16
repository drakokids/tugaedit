namespace TugaEdit.Core.Structured;

public enum StructuredKind
{
    Object,
    Array,
    String,
    Number,
    Boolean,
    Null,
    /// <summary>XML element.</summary>
    Element,
    /// <summary>XML attribute.</summary>
    Attribute,
    /// <summary>XML text between elements.</summary>
    Text,
    /// <summary>YAML alias (*name): shown, not edited.</summary>
    Alias,
}

/// <summary>
/// A node of a JSON / YAML / XML document, with where it is in the text (offsets in chars). The tree editor
/// changes the text only at these positions, so everything else (comments, indentation, quotes) stays.
/// </summary>
public sealed class StructuredNode
{
    public StructuredKind Kind { get; set; }

    /// <summary>Member name, element or attribute name; null for array items and text.</summary>
    public string? Key { get; set; }

    /// <summary>Scalar value (decoded); for an XML element with only text inside, that text.</summary>
    public string? Value { get; set; }

    /// <summary>Whole entry: from the key (or "-" of a YAML item, "&lt;" of an element) to the end of the value.</summary>
    public int Start { get; set; }
    public int End { get; set; }

    public int KeyStart { get; set; } = -1;
    public int KeyEnd { get; set; } = -1;

    /// <summary>The value as written (scalar literal with its quotes, or the whole container).</summary>
    public int ValueStart { get; set; } = -1;
    public int ValueEnd { get; set; } = -1;

    /// <summary>YAML flow collection ({…} / […]).</summary>
    public bool IsFlow { get; set; }

    /// <summary>YAML scalar written with quotes ('…' or "…"): the quote char, else '\0'.</summary>
    public char Quote { get; set; }

    // XML element
    public int InnerStart { get; set; } = -1;
    public int InnerEnd { get; set; } = -1;
    public int CloseKeyStart { get; set; } = -1;
    public int CloseKeyEnd { get; set; } = -1;
    public bool SelfClosing { get; set; }

    public StructuredNode? Parent { get; set; }
    public List<StructuredNode> Children { get; } = [];

    public int Index => Parent?.Children.IndexOf(this) ?? 0;

    public bool IsContainer => Kind is StructuredKind.Object or StructuredKind.Array or StructuredKind.Element;

    public bool IsScalar => Kind is StructuredKind.String or StructuredKind.Number or StructuredKind.Boolean or StructuredKind.Null
        or StructuredKind.Text or StructuredKind.Attribute;

    /// <summary>Child indexes from the root.</summary>
    public IReadOnlyList<int> Path
    {
        get
        {
            var path = new List<int>();
            for (var node = this; node.Parent is not null; node = node.Parent) path.Insert(0, node.Index);
            return path;
        }
    }

    public StructuredNode Add(StructuredNode child)
    {
        child.Parent = this;
        Children.Add(child);
        return child;
    }

    public override string ToString() => $"{Kind} {Key}={Value} [{Start}..{End})";
}

/// <summary>A parsed document: the root, or the error that stopped the parser.</summary>
public sealed class StructuredDocument
{
    public StructuredNode? Root { get; init; }
    public string? Error { get; init; }

    /// <summary>Where the error is (offset in the text), -1 when unknown.</summary>
    public int ErrorOffset { get; init; } = -1;

    /// <summary>Something worth saying that doesn't stop editing (e.g. a YAML file with several documents).</summary>
    public string? Warning { get; init; }

    public StructuredNode? Find(IReadOnlyList<int> path)
    {
        var node = Root;
        foreach (var index in path)
        {
            if (node is null || index < 0 || index >= node.Children.Count) return null;
            node = node.Children[index];
        }
        return node;
    }

    public IEnumerable<StructuredNode> All()
    {
        if (Root is null) yield break;
        var stack = new Stack<StructuredNode>([Root]);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            for (var i = node.Children.Count - 1; i >= 0; i--) stack.Push(node.Children[i]);
        }
    }
}

/// <summary>The text cannot be read as this format (message for the user, position in the text).</summary>
public sealed class StructuredParseException(string message, int offset) : Exception(message)
{
    public int Offset { get; } = offset;
}
