using System;
using System.Collections.Generic;

namespace Stateflows.Common
{
    /// <summary>
    /// Validates and matches colon-separated notification topics using ordinal, case-sensitive literals.
    /// </summary>
    /// <remarks>
    /// A concrete topic is empty or consists of nonempty literal parts. A pattern is nonempty:
    /// each part is a literal, a run of hashes (one arbitrary part per hash), * (zero or more
    /// parts), or + (one or more parts). Literals cannot contain #, *, +, {, or }.
    /// </remarks>
    public static class NotificationTopics
    {
        private static readonly char[] ReservedCharacters = { '#', '*', '+', '{', '}' };

        internal enum TokenKind { Literal, AnyPart, ZeroOrMore, OneOrMore }

        internal readonly struct Token
        {
            public Token(TokenKind kind, string literal = null)
            {
                Kind = kind;
                Literal = literal;
            }

            public TokenKind Kind { get; }
            public string Literal { get; }
        }

        /// <summary>Validates a nonempty pattern, throwing for null or invalid input.</summary>
        public static void ValidatePattern(string pattern) => ParsePattern(pattern);

        /// <summary>Validates a concrete topic, throwing for null or invalid input.</summary>
        public static void ValidateTopic(string topic) => ParseTopic(topic);

        /// <summary>Parses a pattern into an immutable matcher reusable across topics.</summary>
        public static Pattern ParsePattern(string pattern)
        {
            if (pattern == null)
                throw new ArgumentNullException(nameof(pattern));
            if (pattern.Length == 0)
                throw new ArgumentException("A topic pattern cannot be empty.", nameof(pattern));

            var tokens = new List<Token>();
            foreach (var part in pattern.Split(':'))
            {
                if (part.Length == 0)
                    throw new ArgumentException("Pattern parts cannot be empty.", nameof(pattern));

                if (part == "*")
                    tokens.Add(new Token(TokenKind.ZeroOrMore));
                else if (part == "+")
                    tokens.Add(new Token(TokenKind.OneOrMore));
                else if (part[0] == '#')
                {
                    foreach (var character in part)
                    {
                        if (character != '#')
                            throw new ArgumentException("Invalid pattern part.", nameof(pattern));
                        tokens.Add(new Token(TokenKind.AnyPart));
                    }
                }
                else
                {
                    if (part.IndexOfAny(ReservedCharacters) >= 0)
                        throw new ArgumentException("Invalid pattern part.", nameof(pattern));
                    tokens.Add(new Token(TokenKind.Literal, part));
                }
            }

            return new Pattern(tokens.ToArray());
        }

        /// <summary>Parses a concrete topic once for reuse across pattern buckets.</summary>
        public static Topic ParseTopic(string topic)
        {
            if (topic == null)
                throw new ArgumentNullException(nameof(topic));
            if (topic.Length == 0)
                return new Topic(Array.Empty<string>());

            var parts = topic.Split(':');
            foreach (var part in parts)
            {
                if (part.Length == 0 || part.IndexOfAny(ReservedCharacters) >= 0)
                    throw new ArgumentException("Invalid topic part.", nameof(topic));
            }

            return new Topic(parts);
        }

        /// <summary>Validates and matches a pattern and concrete topic.</summary>
        public static bool Matches(string pattern, string topic) => ParsePattern(pattern).MatchesTopic(topic);

        /// <summary>An immutable validated topic for matching against multiple patterns.</summary>
        public sealed class Topic
        {
            private readonly string[] parts;

            internal Topic(string[] parts) => this.parts = parts;

            internal string[] Parts => parts;
        }

        /// <summary>An immutable compiled topic pattern.</summary>
        public sealed class Pattern
        {
            private readonly Token[] tokens;

            internal Pattern(Token[] tokens) => this.tokens = tokens;

            /// <summary>Validates and matches a concrete topic.</summary>
            public bool MatchesTopic(string topic) => MatchesParsedTopic(ParseTopic(topic));

            /// <summary>
            /// Matches a previously parsed topic. Uses O(P*(T+1)) token transitions and O(P) working
            /// memory, where P is the expanded pattern length and T is the number of topic parts.
            /// Literal comparison additionally depends on the lengths of the compared strings.
            /// </summary>
            public bool MatchesParsedTopic(Topic topic)
            {
                if (topic == null)
                    throw new ArgumentNullException(nameof(topic));

                var matches = new bool[tokens.Length + 1];
                matches[0] = true;
                for (var i = 1; i < matches.Length; i++)
                    matches[i] = tokens[i - 1].Kind == TokenKind.ZeroOrMore && matches[i - 1];

                foreach (var part in topic.Parts)
                {
                    var diagonal = matches[0];
                    matches[0] = false;
                    for (var i = 1; i < matches.Length; i++)
                    {
                        var previous = matches[i];
                        var token = tokens[i - 1];
                        switch (token.Kind)
                        {
                            case TokenKind.ZeroOrMore:
                                matches[i] = matches[i - 1] || previous;
                                break;
                            case TokenKind.OneOrMore:
                                matches[i] = diagonal || previous;
                                break;
                            case TokenKind.AnyPart:
                                matches[i] = diagonal;
                                break;
                            default:
                                matches[i] = diagonal && string.Equals(token.Literal, part, StringComparison.Ordinal);
                                break;
                        }
                        diagonal = previous;
                    }
                }

                return matches[tokens.Length];
            }
        }
    }
}
