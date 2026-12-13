using System;

namespace MG.Server.Services
{
    public class RandomNamesUtil
    {
        static Random random = new Random();

        // Animals here match the 3D head models under assets/heads/animals/<animal>.glb
        // (Quaternius "Animated Animal Pack", CC0). The name is "<Color> <Animal>", so the
        // last word selects the model and the colour word tints it.
        static List<string> animalsList = new List<string>
        {
            // Quaternius low-poly full-body animals (GLB) under assets/heads/animals/<animal>.glb
            "Cow",
            "Donkey",
            "Deer",
            "Alpaca",
            "Bull",
            "Fox",
            "Shiba",
            "Husky",
            "Stag",
            "Wolf",
            "Horse",
            "Pony",
        };
        // Twelve plain colours, each a CSS colour name: the client tints a bot's head, pointer and avatar with it.
        static List<string> colorNames = new List<string>
        {
            "Red", "Orange", "Yellow", "Green", "Blue", "Purple", "Pink", "Brown", "Black", "White", "Gray", "Gold",
        };

        public static string GetName()
        {
            string animal = animalsList[random.Next(animalsList.Count)];
            string color = colorNames[random.Next(colorNames.Count)];
            return $"{color} {animal}";
        }

        // The colour a bot's avatar is painted in, one per colour name (CSS's own "Brown" is red, "Blue" too harsh).
        static readonly Dictionary<string, string> avatarColors = new()
        {
            ["Red"] = "#e5484d", ["Orange"] = "#f08c2e", ["Yellow"] = "#f5d33f", ["Green"] = "#3fbf62",
            ["Blue"] = "#3d8bfd", ["Purple"] = "#9b5de5", ["Pink"] = "#f06aa8", ["Brown"] = "#a0693c",
            ["Black"] = "#4a4a4a", ["White"] = "#f2f2f2", ["Gray"] = "#9aa0a6", ["Gold"] = "#e0b43c",
        };

        /// <summary>How a bot looks, from its name "&lt;Colour&gt; &lt;Animal&gt;": "&lt;animal&gt;|&lt;hex&gt;" (its picture
        /// GameContent/heads/animals/&lt;animal&gt;.face.webp, painted in its colour), or null for another name.</summary>
        public static string? Look(string? name)
        {
            var w = (name ?? "").Split(' ');
            return w.Length == 2 && avatarColors.TryGetValue(w[0], out var hex) && animalsList.Contains(w[1]) ? w[1].ToLowerInvariant() + "|" + hex : null;
        }

        /// <summary>A name for one more bot at a table: an animal and a colour that none of the names already there has.</summary>
        public static string GetName(IEnumerable<string> taken)
        {
            var used = taken.Select(n => n.Split(' ')).ToList();
            var animals = animalsList.Where(a => !used.Any(u => u[^1] == a)).ToList();
            var colors = colorNames.Where(c => !used.Any(u => u[0] == c)).ToList();
            if (animals.Count == 0) animals = animalsList;   // more bots than animals: they start again
            if (colors.Count == 0) colors = colorNames;
            return $"{colors[random.Next(colors.Count)]} {animals[random.Next(animals.Count)]}";
        }
    }
}
