// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Server.Editing;

/// <summary>
/// A document's recent changes, each as the whole text before and after it, newest last (Phase 16h): the
/// designer's steps, the IDE's updates it took and the texts it rebased on. An IDE update computed against an older
/// text is rebased through the changes since that text, one at a time. Also remembers the IDE's updates already taken
/// (by base and text, so a retransmission is recognised) and the buffers the IDE handed over with a <c>host/editFile</c>
/// refusal. Thread-safe; bounded.
/// </summary>
internal sealed class TextHistory
{
    private const int MaxChanges = 32;
    private const int MaxRemembered = 16;

    private readonly object gate = new();
    private readonly List<(string Before, string After)> changes = [];
    private readonly Dictionary<string, string> hashes = new(StringComparer.Ordinal); // text → its hash, for the recorded texts
    private readonly List<string> handed = [];

    // The last IDE update taken (base hash and text): a retransmission is only ever of that one.
    private (string BaseHash, string Text)? taken;

    /// <summary>Records a change of the document's text.</summary>
    public void AddChange(string before, string after)
    {
        if (before == after)
        {
            return;
        }

        string beforeHash = Hash(before);
        string afterHash = Hash(after);
        lock (gate)
        {
            changes.Add((before, after));
            hashes[before] = beforeHash;
            hashes[after] = afterHash;
            if (changes.Count > MaxChanges)
            {
                changes.RemoveAt(0);
                var kept = new HashSet<string>(changes.SelectMany(c => new[] { c.Before, c.After }), StringComparer.Ordinal);
                foreach (string text in hashes.Keys.Where(t => !kept.Contains(t)).ToArray())
                {
                    hashes.Remove(text);
                }
            }
        }
    }

    /// <summary>Forgets the last recorded change if it is this one (the edit was taken back before anyone got its text).</summary>
    public void RemoveLast(string before, string after)
    {
        lock (gate)
        {
            if (changes.Count > 0 && changes[^1] == (before, after))
            {
                changes.RemoveAt(changes.Count - 1);
            }
        }
    }

    /// <summary>The SHA-256 of a text's UTF-8 bytes, lower-case hex (the protocol's base hash).</summary>
    public static string Hash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    /// <summary>Gets a text the document had (before or after one of the recorded changes) with this hash, or null.</summary>
    public string? TextWithHash(string hash)
    {
        lock (gate)
        {
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                if (hashes[changes[i].After] == hash)
                {
                    return changes[i].After;
                }

                if (hashes[changes[i].Before] == hash)
                {
                    return changes[i].Before;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Gets the recorded changes that lead from <paramref name="from"/> to <paramref name="to"/>, in order, or null when
    /// they do not (the history is too short, or the texts did not follow from each other).
    /// </summary>
    public IReadOnlyList<(string Before, string After)>? Chain(string from, string to)
    {
        lock (gate)
        {
            for (int start = changes.Count - 1; start >= 0; start--)
            {
                if (changes[start].Before != from)
                {
                    continue;
                }

                var chain = new List<(string Before, string After)> { changes[start] };
                string at = changes[start].After;
                for (int i = start + 1; i < changes.Count && at != to; i++)
                {
                    if (changes[i].Before == at)
                    {
                        chain.Add(changes[i]);
                        at = changes[i].After;
                    }
                }

                if (at == to)
                {
                    return chain;
                }
            }
        }

        return null;
    }

    /// <summary>Remembers a buffer the IDE handed over with a <c>host/editFile</c> refusal.</summary>
    public void AddHanded(string text) => Remember(handed, text);

    /// <summary>Gets a value indicating whether the IDE handed this buffer over with a refusal.</summary>
    public bool WasHanded(string text)
    {
        lock (gate)
        {
            return handed.Contains(text);
        }
    }

    /// <summary>
    /// Remembers the IDE update the designer took last (rebased, dropped or as it was), by its base and text; an older one
    /// is forgotten.
    /// </summary>
    public void AddTaken(string baseHash, string text)
    {
        lock (gate)
        {
            taken = (baseHash, text);
        }
    }

    /// <summary>
    /// Gets a value indicating whether an update (base and text) is a retransmission: the last update taken, and the
    /// document's text (<paramref name="current"/>) followed from its text through recorded changes. The same base and
    /// text typed again after a newer update (typing deleted and retyped) is not one.
    /// </summary>
    public bool IsRetransmission(string baseHash, string text, string current)
    {
        lock (gate)
        {
            return taken is var (lastBase, lastText) && lastBase == baseHash && lastText == text && (text == current || Chain(text, current) is not null);
        }
    }

    private void Remember(List<string> list, string text)
    {
        lock (gate)
        {
            list.Remove(text);
            list.Add(text);
            if (list.Count > MaxRemembered)
            {
                list.RemoveAt(0);
            }
        }
    }
}
