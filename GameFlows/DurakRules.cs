using System;
using System.Collections.Generic;

namespace MG.Server.GameFlows
{
    // Pure Durak (Дурак) engine — no game-entity deps, so it's unit-testable.
    // 36-card deck: ranks 6..10, J(11), Q(12), K(13), A(14) in four suits.
    // Suits: 'C' clubs, 'D' diamonds, 'H' hearts, 'S' spades.
    // A trump suit is chosen from the bottom card of the deck. A defending card beats an
    // attacking card if it's the same suit and higher rank, or a trump beating a non-trump.
    // A table of more than six plays with two such decks: every card is there twice, and a card
    // never beats its twin (same suit, same rank).
    public static class DurakRules
    {
        public const int HandSize = 6;
        public static readonly char[] Suits = { 'C', 'D', 'H', 'S' };
        public static readonly int[] Ranks = { 6, 7, 8, 9, 10, 11, 12, 13, 14 };

        /// <summary>How many 36-card decks a table of this many players needs: one up to six, two above.</summary>
        public static int DecksFor(int players) => players > 6 ? 2 : 1;

        // A card is a rank + suit, and which deck it came from (0 or 1) so the twins of two decks
        // stay apart in a hand. Game state keeps cards as their codes.
        public struct Card
        {
            public int Rank;
            public char Suit;
            public int Copy;
            public Card(int rank, char suit, int copy = 0) { Rank = rank; Suit = suit; Copy = copy; }
            public string Code => $"{Rank}{Suit}" + (Copy == 1 ? "b" : ""); // e.g. "14S" (ace of spades), "6H", "6Hb" (its twin)
        }

        public static Card Parse(string code)
        {
            int copy = code.EndsWith("b") ? 1 : 0;
            if (copy == 1) code = code[..^1];
            return new Card(int.Parse(code[..^1]), code[^1], copy);
        }

        /// <summary>The 36-card deck, or two of them (<paramref name="decks"/> = 2).</summary>
        public static List<Card> BuildDeck(int decks = 1)
        {
            var deck = new List<Card>(36 * decks);
            for (int d = 0; d < decks; d++)
                foreach (var s in Suits)
                    foreach (var r in Ranks)
                        deck.Add(new Card(r, s, d));
            return deck;
        }

        // Fisher–Yates shuffle in place.
        public static void Shuffle(List<Card> deck, Random rnd)
        {
            for (int i = deck.Count - 1; i > 0; i--)
            {
                int j = rnd.Next(i + 1);
                (deck[i], deck[j]) = (deck[j], deck[i]);
            }
        }

        /// <summary>Does <paramref name="defender"/> beat <paramref name="attacker"/> given the trump suit?</summary>
        public static bool Beats(Card defender, Card attacker, char trump)
        {
            if (defender.Suit == attacker.Suit) return defender.Rank > attacker.Rank;
            return defender.Suit == trump && attacker.Suit != trump;
        }

        // ---- display helpers (map to the card art in GameContent/games/common/PNG-cards) ----

        public static string RankName(int rank) => rank switch
        {
            11 => "jack",
            12 => "queen",
            13 => "king",
            14 => "ace",
            _ => rank.ToString(), // 6..10
        };

        public static string SuitName(char suit) => suit switch
        {
            'C' => "clubs",
            'D' => "diamonds",
            'H' => "hearts",
            'S' => "spades",
            _ => "spades",
        };

        // e.g. Card(11,'H') -> "common/PNG-cards/jack_of_hearts2.webp"
        // Face cards (J/Q/K) use the fancier illustrated "2" artwork; numbers & aces stay plain.
        public static string FrontUrl(Card c)
        {
            string suffix = (c.Rank >= 11 && c.Rank <= 13) ? "2" : "";
            return $"common/PNG-cards/{RankName(c.Rank)}_of_{SuitName(c.Suit)}{suffix}.webp";
        }
    }
}
