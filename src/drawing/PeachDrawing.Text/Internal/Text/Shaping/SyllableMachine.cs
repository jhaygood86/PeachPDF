using System.Collections.Generic;
using System.Linq;

namespace PeachDrawing.Text.Internal.Text.Shaping
{
    /// <summary>A regular expression over a syllable grammar's symbols, the pieces HarfBuzz's Ragel machines are written in.</summary>
    internal abstract record SyllablePattern
    {
        public sealed record Symbol(ulong Set) : SyllablePattern;

        public sealed record Sequence(SyllablePattern[] Parts) : SyllablePattern;

        public sealed record Choice(SyllablePattern[] Options) : SyllablePattern;

        public sealed record Repeat(SyllablePattern Part) : SyllablePattern;

        public static SyllablePattern Any(params int[] symbols) => new Symbol(symbols.Aggregate(0UL, (set, s) => set | (1UL << s)));

        public static SyllablePattern Seq(params SyllablePattern[] parts) => new Sequence(parts);

        public static SyllablePattern Or(params SyllablePattern[] options) => new Choice(options);

        public static SyllablePattern Opt(SyllablePattern part) => new Choice([part, new Sequence([])]);

        public static SyllablePattern Star(SyllablePattern part) => new Repeat(part);
    }

    /// <summary>
    /// A Ragel longest-match scanner: at each position it takes the longest text any rule matches, the earlier rule when two
    /// match the same length. The rules are compiled into one deterministic automaton, so a match is read in one pass.
    /// </summary>
    internal sealed class SyllableMachine
    {
        private const int NoRule = -1;

        private readonly int _symbols;
        private readonly int[] _next;
        private readonly int[] _accepts;

        public SyllableMachine(int symbols, IReadOnlyList<SyllablePattern> rules)
        {
            _symbols = symbols;

            var states = new List<(ulong Set, int Target)>();
            var empty = new List<List<int>>();
            var acceptOf = new Dictionary<int, int>();

            int New()
            {
                states.Add((0, -1));
                empty.Add([]);
                return states.Count - 1;
            }

            int Build(SyllablePattern pattern, int from)
            {
                switch (pattern)
                {
                    case SyllablePattern.Symbol symbol:
                        int start = New(), end = New();
                        empty[from].Add(start);
                        states[start] = (symbol.Set, end);
                        return end;
                    case SyllablePattern.Sequence sequence:
                        foreach (SyllablePattern part in sequence.Parts)
                            from = Build(part, from);
                        return from;
                    case SyllablePattern.Choice choice:
                        int join = New();
                        foreach (SyllablePattern option in choice.Options)
                        {
                            int branch = New();
                            empty[from].Add(branch);
                            empty[Build(option, branch)].Add(join);
                        }
                        return join;
                    default:
                        var repeat = (SyllablePattern.Repeat)pattern;
                        int loop = New(), exit = New();
                        empty[from].Add(loop);
                        empty[Build(repeat.Part, loop)].Add(loop);
                        empty[loop].Add(exit);
                        return exit;
                }
            }

            int root = New();
            for (var r = 0; r < rules.Count; r++)
            {
                int branch = New();
                empty[root].Add(branch);
                acceptOf[Build(rules[r], branch)] = r;
            }

            SortedSet<int> Close(IEnumerable<int> seed)
            {
                var closed = new SortedSet<int>();
                var pending = new Stack<int>(seed);
                while (pending.Count > 0)
                {
                    int state = pending.Pop();
                    if (closed.Add(state))
                    {
                        foreach (int reached in empty[state])
                            pending.Push(reached);
                    }
                }
                return closed;
            }

            var sets = new List<SortedSet<int>>();
            var ids = new Dictionary<string, int>();
            var table = new List<int>();
            var accepts = new List<int>();

            int Id(SortedSet<int> set)
            {
                if (set.Count == 0)
                    return -1;
                string key = string.Join(',', set);
                if (ids.TryGetValue(key, out int id))
                    return id;
                ids[key] = id = sets.Count;
                sets.Add(set);
                accepts.Add(set.Where(acceptOf.ContainsKey).Select(s => acceptOf[s]).DefaultIfEmpty(NoRule).Min());
                return id;
            }

            Id(Close([root]));
            for (var d = 0; d < sets.Count; d++)
            {
                SortedSet<int> set = sets[d];
                for (var symbol = 0; symbol < symbols; symbol++)
                    table.Add(Id(Close(set.Where(s => (states[s].Set & (1UL << symbol)) != 0).Select(s => states[s].Target))));
            }

            _next = [.. table];
            _accepts = [.. accepts];
        }

        /// <summary>The longest match starting at <paramref name="start"/> and the rule that made it; a length of zero means no
        /// rule matches even one symbol.</summary>
        public (int Length, int Rule) Match<TSymbols>(TSymbols symbols, int start) where TSymbols : IReadOnlyList<byte>
        {
            int state = 0, length = 0, rule = NoRule;
            for (int i = start; i < symbols.Count; i++)
            {
                state = _next[state * _symbols + symbols[i]];
                if (state < 0)
                    break;
                if (_accepts[state] != NoRule)
                    (length, rule) = (i - start + 1, _accepts[state]);
            }
            return (length, rule);
        }
    }
}
