using System.Text;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// Builds a nested <see cref="UiValue"/> tree (objects, arrays, numbers, strings, booleans, nulls)
/// over Rusty Engine's <see cref="StructuredValueNode"/> representation without retaining borrowed storage.
/// </summary>
internal sealed class UiValueBuilder
{
    private StructuredValueNode[] nodes = new StructuredValueNode[128];
    private uint[] edges = new uint[128];
    private byte[] utf8 = new byte[2048];
    private int nodeCount;
    private int edgeCount;
    private int utf8Count;

    internal uint Null() => Add(StructuredValueKind.Null);

    internal uint Boolean(bool value) => Add(StructuredValueKind.Bool, boolValue: value ? 1u : 0u);

    internal uint Number(double value) => Add(StructuredValueKind.Number, numberValue: value);

    internal uint String(string value)
    {
        (uint offset, uint length) = Bytes(value);
        return Add(StructuredValueKind.String, textOffset: offset, textLength: length);
    }

    internal uint Object(params (string Key, uint Value)[] fields) => Object((IReadOnlyList<(string Key, uint Value)>)fields);

    internal uint Object(IReadOnlyList<(string Key, uint Value)> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        uint firstEdge = checked((uint)edgeCount);
        for (int i = 0; i < fields.Count; i++)
        {
            (string key, uint value) = fields[i];
            if (value >= (uint)nodeCount) throw new ArgumentOutOfRangeException(nameof(fields));
            (uint offset, uint length) = Bytes(key);
            StructuredValueNode node = nodes[checked((int)value)];
            uint keyedValue = checked((uint)nodeCount);
            AddNode(node with { KeyOffset = offset, KeyLen = length });
            AddEdge(keyedValue);
        }

        return Add(StructuredValueKind.Object, firstEdge: firstEdge, childCount: checked((uint)fields.Count));
    }

    internal uint Array(IReadOnlyList<uint> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        uint firstEdge = checked((uint)edgeCount);
        for (int i = 0; i < values.Count; i++)
        {
            uint value = values[i];
            if (value >= (uint)nodeCount) throw new ArgumentOutOfRangeException(nameof(values));
            AddEdge(value);
        }

        return Add(StructuredValueKind.Array, firstEdge: firstEdge, childCount: checked((uint)values.Count));
    }

    internal UiValue Build(uint root)
    {
        if (root >= (uint)nodeCount) throw new ArgumentOutOfRangeException(nameof(root));
        return new UiValue(
            nodes.AsSpan(0, nodeCount).ToArray(),
            edges.AsSpan(0, edgeCount).ToArray(),
            root,
            utf8.AsSpan(0, utf8Count).ToArray());
    }

    private uint Add(
        StructuredValueKind kind,
        uint boolValue = 0,
        double numberValue = 0,
        uint textOffset = 0,
        uint textLength = 0,
        uint firstEdge = 0,
        uint childCount = 0)
    {
        uint index = checked((uint)nodeCount);
        AddNode(new StructuredValueNode(kind, boolValue, numberValue, KeyOffset: 0, KeyLen: 0, textOffset, textLength, firstEdge, childCount));
        return index;
    }

    private void AddNode(StructuredValueNode node)
    {
        Reserve(ref nodes, nodeCount + 1);
        nodes[nodeCount++] = node;
    }

    private void AddEdge(uint edge)
    {
        Reserve(ref edges, edgeCount + 1);
        edges[edgeCount++] = edge;
    }

    private (uint Offset, uint Length) Bytes(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Reserve(ref utf8, utf8Count + Encoding.UTF8.GetByteCount(value));
        int written = Encoding.UTF8.GetBytes(value, utf8.AsSpan(utf8Count));
        uint offset = checked((uint)utf8Count);
        utf8Count += written;
        return (offset, checked((uint)written));
    }

    private static void Reserve<T>(ref T[] storage, int needed)
    {
        if (needed > storage.Length) System.Array.Resize(ref storage, Math.Max(needed, storage.Length * 2));
    }
}
