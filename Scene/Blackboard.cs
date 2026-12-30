using System.Numerics;
using System.Runtime.InteropServices;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>A zero lifetime keeps the value until removal. A key has one type until removed.</summary>
public readonly record struct BlackboardFact(string Key, Vector3? Position, double Number, double SecondsLeft);

/// <summary>Shared, runtime-only facts for agents and game scripts on the simulation thread.</summary>
[EngineType("Blackboard")]
public sealed class Blackboard : ScriptComponent
{
    public const int Capacity = 64;
    private readonly List<BlackboardFact> _facts = [];
    public ReadOnlySpan<BlackboardFact> Facts => CollectionsMarshal.AsSpan(_facts);

    internal static bool ValidKey(string? key)
    {
        if (key is not { Length: > 0 and <= 48 }) return false;
        foreach (char c in key)
            if (!(char.IsLetterOrDigit(c) || c is '_' or '-' or '.')) return false;
        return true;
    }

    private int Find(string key)
    {
        if (!ValidKey(key)) throw new ArgumentException("Use 1 to 48 letters, digits, underscores, dashes or dots.", nameof(key));
        for (int i = 0; i < _facts.Count; i++)
            if (_facts[i].Key == key) return i;
        return -1;
    }

    public bool Contains(string key) => Find(key) >= 0;

    public bool TryPosition(string key, out Vector3 position)
    {
        int index = Find(key);
        if (index >= 0 && _facts[index].Position is { } point)
        {
            position = point;
            return true;
        }
        position = default;
        return false;
    }

    public bool TryNumber(string key, out double value)
    {
        int index = Find(key);
        bool found = index >= 0 && !_facts[index].Position.HasValue;
        value = found ? _facts[index].Number : 0;
        return found;
    }

    public bool TrySet(string key, Vector3 position, double seconds = 0)
    {
        if (!float.IsFinite(position.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(position));
        return Put(new(key, position, 0, seconds));
    }

    public bool TrySet(string key, double number, double seconds = 0)
    {
        if (!double.IsFinite(number)) throw new ArgumentOutOfRangeException(nameof(number));
        return Put(new(key, null, number, seconds));
    }

    private bool Put(BlackboardFact fact)
    {
        if (fact.SecondsLeft is not (>= 0 and <= 86400))
            throw new ArgumentOutOfRangeException(nameof(fact), "Expected a lifetime of 0 to 86400 seconds.");
        int index = Find(fact.Key);
        if (index >= 0)
        {
            if (_facts[index].Position.HasValue != fact.Position.HasValue) return false;
            _facts[index] = fact;
        }
        else
        {
            if (_facts.Count >= Capacity) return false;
            _facts.Add(fact);
        }
        return true;
    }

    public bool Remove(string key)
    {
        int index = Find(key);
        if (index < 0) return false;
        _facts.RemoveAt(index);
        return true;
    }

    internal void BeginStep(double delta)
    {
        int count = 0;
        for (int i = 0; i < _facts.Count; i++)
        {
            var fact = _facts[i];
            if (fact.SecondsLeft > 0)
            {
                if (fact.SecondsLeft <= delta + 1e-10) continue;
                fact = fact with { SecondsLeft = fact.SecondsLeft - delta };
            }
            _facts[count++] = fact;
        }
        if (count != _facts.Count) _facts.RemoveRange(count, _facts.Count - count);
    }

    public override void Stop() => _facts.Clear();
}
