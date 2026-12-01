using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DialogueFactFocus;

internal static class FactFocus
{
    internal enum Facet { Direction, Price, Home, Frequency, Purpose }
    internal const string Marker = "(Relevant scene facts: ";
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static bool Has(string s, string re) => Regex.IsMatch(s, re, I);
    private sealed class Fact
    {
        internal string Owner, Text;
        internal HashSet<string> Terms;
        internal Fact(string owner, string text) { Owner = owner; Text = text; Terms = Words(text); }
        internal string Label => Owner.Length == 0 ? Text : Owner + ": " + Text;
    }
    private static readonly HashSet<string> Stop = new HashSet<string>((
        "this that here there where which point please from want goes going trying left right looking across " +
        "road street have just tonight what charge much need could would should your their onto still them " +
        "like know hear said home whom come does with tell these those night direction way into been morning " +
        "mean maybe building place again thanks asking can you the and for are was how get find reach out " +
        "why mine able per cost costs price rate worth from some about money gold").Split(' '));
    private static HashSet<string> Words(string s) => new HashSet<string>(Regex.Matches(s.ToLowerInvariant(), @"\b[a-z]{3,}\b")
        .Cast<Match>().Select(m => m.Value).Where(w => !Stop.Contains(w)).Select(w => w.TrimEnd('s')));

    internal static string Spoken(string s) => string.IsNullOrWhiteSpace(s) || s.Length > 2400 ? "" :
        Regex.Replace(s, @"\*[^*]*(?:\*|$)|\([^()]*\)", " ").Trim();

    internal static List<Facet> Intents(string q)
    {
        var facets = new List<Facet>();
        if (q.Length == 0) return facets;
        if (Has(q, @"\b(?:where|how far)\b.{0,45}\b(?:you live|your (?:home|cabin|house)|from here to your)\b")) facets.Add(Facet.Home);
        else if (Has(q, @"\b(?:where (?:is|are)|where's|point .{0,40}out|how (?:do|can) I (?:find|get)|which way|how do I reach)\b")) facets.Add(Facet.Direction);
        if (Has(q, @"\b(?:how much|what.{0,30}(?:charge|cost|price)|nightly rate)\b")) facets.Add(Facet.Price);
        if (Has(q, @"\b(?:you|your)\b") && !Has(q, @"\b(?:how often|how frequently|how many times) (?:does|is|has)\b") &&
            Has(q, @"\b(?:how often|how frequently|how many times)\b")) facets.Add(Facet.Frequency);
        if (Has(q, @"\b(?:why (?:do |did |would )?you (?:come|visit|travel)|why (?:are|were) you here|what brings you|what do you come .{0,20}for)\b"))
            facets.Add(Facet.Purpose);
        return facets;
    }

    private static bool Fits(Facet facet, string s)
    {
        switch (facet)
        {
            case Facet.Direction: return Has(s, @"\b(?:across|opposite|beside|next to|north|south|east|west|behind|between|left of|right of)\b");
            case Facet.Price: return Has(s, @"\b(?:gold|coins?|coppers?|silver pieces?)\b") && Has(s, @"\b(?:\d+|one|two|five|ten|twenty|fifty|hundred)\b");
            case Facet.Home: return Has(s, @"\b(?:lives?|resides?|(?:his|her|their) (?:home|cabin))\b");
            case Facet.Frequency: return Has(s, @"\b(?:daily|weekly|monthly|every (?:\w+ ){0,1}(?:day|week|month|fortnight|night|morning|evening)|(?:once|twice|times) (?:a|per|each))\b");
            case Facet.Purpose: return Has(s, @"\b(?:to (?:supply|sell|deliver|buy|collect|trade|visit|help|work)|because|in order to)\b");
            default: return false;
        }
    }

    private static bool Safe(string s) => s.Length > 0 && s.IndexOfAny(new[] { '<','>','*','\n','\r','|','(',')' }) < 0;
    private static void Add(List<Fact> facts, string owner, string source, string topic = "")
    {
        int traits = source.IndexOf("Personality:", StringComparison.Ordinal);
        if (traits >= 0) source = source.Substring(0, traits);
        foreach (var s in Regex.Split(source.Trim(), @"(?<=[.!?])\s+"))
            if (s.Length >= 10 && s.Length + owner.Length + topic.Length <= 238 && Safe(s) &&
                !Has(s, @"\b(?:instructions?|ignore previous|POV)\b"))
                facts.Add(new Fact(owner, topic + s));
    }

    private static List<Fact> ReadLore(string lore)
    {
        var facts = new List<Fact>();
        bool roster = false;
        string owner = "";
        foreach (string raw in lore.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("Name: ", StringComparison.Ordinal)) { owner = line.Substring(6).Trim(); roster = true; continue; }
            if (line.StartsWith("These are the other characters", StringComparison.Ordinal) ||
                Has(line, @"^(?:Other )?Characters .+ knows.*:$")) { roster = true; owner = ""; continue; }
            if (roster && line.StartsWith("Character description: ", StringComparison.Ordinal) &&
                owner.Length <= 60 && Safe(owner)) Add(facts, owner, line.Substring("Character description: ".Length));
            // Non-roster lore entries have a game-supplied topic label. Do not
            // promote free-form memories, player speech or memories XML.
            else if (!roster && Regex.IsMatch(line, @"^[\p{L}][\p{L}\p{N} '\-]{0,60}: "))
            {
                int colon = line.IndexOf(": ", StringComparison.Ordinal) + 2;
                Add(facts, "", line.Substring(colon), line.Substring(0, colon));
            }
        }
        return facts;
    }

    // GetEnvironmentString is injected once per assembled prompt, not necessarily
    // in the most recent user message. Never scan assistant prose for profile facts.
    private static bool ReadEnvironment(string raw, int start, string user, string assistant,
        string active, List<Fact> facts, out string location)
    {
        location = "";
        string card = "\nThis is the character description of " + active + ":";
        bool found = false;
        for (int at = raw.IndexOf(user, start, StringComparison.Ordinal); at >= 0;)
        {
            int next = raw.IndexOf(assistant, at + user.Length, StringComparison.Ordinal);
            if (next < 0) return false;
            var block = raw.Substring(at + user.Length, next - at - user.Length).Replace("\r\n", "\n");
            int c = block.IndexOf(card, StringComparison.Ordinal);
            int loc = block.IndexOf("Current location: ", StringComparison.Ordinal);
            if (c >= 0 && loc >= 0 && loc < c)
            {
                if (found || block.IndexOf(card, c + card.Length, StringComparison.Ordinal) >= 0) return false;
                found = true;
                int p = loc + "Current location: ".Length;
                string place = block.Substring(p, block.IndexOf('\n', p) - p);
                place = Regex.Split(place, @": |(?<=[.!?])\s+")[0].Trim().TrimEnd('.');
                // Location names generated by the game include e.g. "Outside
                // (Forest)". Allow a parenthesized place qualifier, not delimiters
                // or arbitrary trailing prompt text.
                if (place.Length <= 100 && Regex.IsMatch(place,
                    @"^[\p{L}\p{N}][\p{L}\p{N} .,'’&/\-]*(?:\([\p{L}\p{N} .,'’&/\-]+\))?$")) location = place;
                int first = c + card.Length;
                int end = block.IndexOf("\n\n", first, StringComparison.Ordinal);
                var description = block.Substring(first, (end < 0 ? block.Length : end) - first).Trim();
                foreach (string s in description.Split('\n'))
                {
                    if (s.Contains(":") && !s.Contains("Personality:")) break;
                    Add(facts, active, s);
                    if (s.Contains("Personality:")) break;
                }
            }
            at = raw.IndexOf(user, next + assistant.Length, StringComparison.Ordinal);
        }
        return found;
    }

    internal static string Apply(string raw, string active, string user, string assistant,
        string q, string history, List<Facet> facets, int limit)
    {
        if (limit < 1 || facets.Count == 0 || string.IsNullOrEmpty(raw) || string.IsNullOrEmpty(user) ||
            string.IsNullOrEmpty(assistant) || user == assistant || !Safe(active)) return raw;
        limit = Math.Min(3, limit);
        int at = raw.LastIndexOf(assistant, StringComparison.Ordinal);
        int lastUser = raw.LastIndexOf(user, StringComparison.Ordinal);
        if (lastUser < 0 || at < lastUser + user.Length || raw.IndexOf(Marker, lastUser, StringComparison.Ordinal) >= 0) return raw;
        var tail = raw.Substring(at + assistant.Length).Trim();
        if (tail.Length != 0 && tail != active + ": *") return raw;
        int kb = raw.IndexOf("Knowledge Base:", StringComparison.Ordinal);
        int intro = raw.IndexOf("\n\nBegin dialog.", StringComparison.Ordinal);
        if (kb < 0 || intro <= kb || intro > raw.IndexOf(user, StringComparison.Ordinal) || intro >= lastUser) return raw;
        kb += "Knowledge Base:".Length;
        var facts = ReadLore(raw.Substring(kb, intro - kb));
        if (!ReadEnvironment(raw, intro, user, assistant, active, facts, out var location)) return raw;
        var now = Words(q); var prior = Words(history);
        var item = Regex.Match(q, @"\bhow much (?:does|do) (.+?) cost\b|\b(?:for|price of|cost of|how much (?:is|are))\s+([^?,.!;]+)", I);
        var requested = Words(item.Groups[1].Success ? item.Groups[1].Value : item.Groups[2].Value);
        var activity = Regex.Match(q, @"\b(?:how often|how frequently|how many times) (?:do|did|would|will) you ([^,?.!;]+)", I);
        var activityTerms = Words(Regex.Split(activity.Groups[1].Value, @"\band (?:why|how|where|when|what)\b", I)[0]);
        activityTerms.ExceptWith(new[] { "visit","travel","come","town","often","usually","normally" });
        bool otherSubject = Has(q, @"\b(?:why|how often) (?:does|did|is|has)\b") ||
            facts.Where(f => f.Owner.Length != 0 && f.Owner != active).Select(f => f.Owner).Distinct()
                 .Any(n => Has(q, @"\b(?:does|did|is|are|do|has|have|often|frequently|why)\s+" + Regex.Escape(n) + @"\b"));
        var selected = new List<string>();
        bool withPlace = false;
        foreach (var facet in facets)
        {
            if (otherSubject && facet != Facet.Direction) continue;
            Fact best = null;
            int bestScore = -1;
            bool tied = false;
            foreach (var f in facts)
            {
                if ((facet != Facet.Direction && f.Owner != active) || !Fits(facet, f.Text)) continue;
                if (facet == Facet.Price && requested.Count > 0 && !requested.Overlaps(f.Terms)) continue;
                if (facet == Facet.Frequency && activityTerms.Count > 0 && !activityTerms.Overlaps(f.Terms)) continue;
                int currentHits = now.Count(f.Terms.Contains);
                if (facet == Facet.Direction && now.Count > 0 && currentHits == 0) continue;
                int score = 5 * currentHits + prior.Count(f.Terms.Contains);
                if (facet == Facet.Price && Has(q, @"\b(?:night|nightly)\b") && Has(f.Text, @"\b(?:night|nightly)\b")) score += 5;
                if ((facet == Facet.Price || facet == Facet.Direction) && score == 0) continue;
                if (score > bestScore) { best = f; bestScore = score; tied = false; }
                else if (score == bestScore && best.Label != f.Label) tied = true;
            }
            if (best == null || tied) continue;
            if (!selected.Contains(best.Label)) selected.Add(best.Label);
            if (facet == Facet.Direction && Has(q, @"\b(?:here|there|it)\b")) withPlace = true;
        }
        if (selected.Count == 0) return raw;
        // Prefer primary answers. Add current place only if a slot remains.
        if (withPlace && location.Length > 0 && selected.Count < limit) selected.Insert(0, "Current location: " + location + ".");
        var kept = new List<string>();
        int length = 0;
        foreach (string s in selected.Take(limit))
        {
            if (length + s.Length > 520) continue;
            kept.Add(s); length += s.Length + 3;
        }
        if (kept.Count == 0) return raw;
        return raw.Insert(at, "\n\n" + Marker + string.Join(" | ", kept) +
            " Use what answers the question, in your own words." +
            (withPlace ? " Keep directions relative to their stated landmark." : "") + ")");
    }
}
