// The page and the trainer take the settings and the step count from the same recipe (TR-3.5).
using System;
using System.Collections.Generic;
using System.Globalization;

public class Recipe {
    public readonly string Name;
    public readonly int Rows, Passes, Tokens, Accumulate, Rank;
    public readonly double Rate;

    internal Recipe(string name, int rows, int passes, int tokens, int accumulate, int rank, double rate) {
        Name = name;
        Rows = rows;
        Passes = passes;
        Tokens = tokens;
        Accumulate = accumulate;
        Rank = rank;
        Rate = rate;
    }

    public int Steps(int rowsOfData) {
        if (rowsOfData <= 0) return 0;
        return Math.Min(Rows, rowsOfData) * Passes / Accumulate;
    }
}

public static class TrainPlan {
    // Each row gives the name, rows, passes, tokens, examples per step, rank and rate.
    public static readonly Recipe QuickTry = new Recipe("Quick try",   200, 1,  512, 4,  8, 0.0002);
    public static readonly Recipe Standard = new Recipe("Standard",   2000, 2, 1024, 8, 16, 0.0002);
    public static readonly Recipe Thorough = new Recipe("Thorough",  20000, 3, 2048, 8, 16, 0.0001);

    // Python also counts the four separators U+001C to U+001F as white space.
    internal static bool IsBlank(string value) {
        if (value == null) return true;
        foreach (char c in value) {
            if (!char.IsWhiteSpace(c) && (c < '\u001c' || c > '\u001f')) return false;
        }
        return true;
    }

    // A zero character ends the Windows command line, even inside a name.
    public static bool CanPassName(string name) {
        return !IsBlank(name) && name.IndexOf('\0') < 0;
    }

    static bool BadPath(string path) {
        return !CanPassName(path) || path[0] == '-';
    }

    // Join a name like --cpu to its option so the trainer never reads it as a switch.
    static void AddColumn(List<string> args, string option, string name) {
        if (name[0] == '-') args.Add(option + "=" + name);
        else {
            args.Add(option);
            args.Add(name);
        }
    }

    // For pairs, column is the question. Null means no run.
    public static string[] Arguments(string model, string data, string output, string kind,
                                     string column, string answer, Recipe recipe, int rowsOfData) {
        int steps = recipe.Steps(rowsOfData);
        if (steps == 0 || BadPath(model) || BadPath(data) || BadPath(output) || !CanPassName(column)) return null;
        var args = new List<string>();
        args.AddRange(new string[] { "--model", model, "--data", data, "--out", output, "--kind", kind });
        if (kind == "pairs") {
            if (!CanPassName(answer)) return null;
            AddColumn(args, "--ask", column);
            AddColumn(args, "--answer", answer);
        } else if (kind == "chat" || kind == "text") {
            AddColumn(args, "--column", column);
        } else return null;

        var culture = CultureInfo.InvariantCulture;
        args.AddRange(new string[] {
            "--rows", recipe.Rows.ToString(culture),
            "--passes", recipe.Passes.ToString(culture),
            "--tokens", recipe.Tokens.ToString(culture),
            "--accumulate", recipe.Accumulate.ToString(culture),
            "--rank", recipe.Rank.ToString(culture),
            "--rate", recipe.Rate.ToString(culture),
            "--steps", steps.ToString(culture)
        });
        return args.ToArray();
    }
}
