// A dataset gets its mark from its columns (TR-2.1). The caller reads the card or the first rows.
using System;
using System.Collections.Generic;

public enum DataMark { Ready, NeedsMapping, NeedsToken, NotForTraining }

public class Column {
    public string Name, Type;     // "string" for text or "list" for a list of items
    public string[] ItemFields;   // the names of the text fields of one item in a list of objects
}

public class DatasetShape {
    public DataMark Mark;
    public string Kind, Why;
    public string Column;        // the list for chat or the column for plain text
    public string Ask, Answer;   // the two columns for pairs

    static readonly string[][] Pairs = {
        new string[] { "instruction", "output" },
        new string[] { "prompt", "completion" },
        new string[] { "prompt", "response" },
        new string[] { "question", "answer" },
        new string[] { "input", "output" }
    };

    static bool IsChatList(Column column) {
        string[] fields = column.ItemFields;
        if (column.Type != "list" || fields == null) return false;
        return (Array.IndexOf(fields, "role") >= 0 && Array.IndexOf(fields, "content") >= 0)
            || (Array.IndexOf(fields, "from") >= 0 && Array.IndexOf(fields, "value") >= 0);
    }

    static DatasetShape Pair(string ask, string answer) {
        return new DatasetShape {
            Mark = DataMark.Ready, Kind = "pairs", Ask = ask, Answer = answer,
            Why = "Forge can use the two columns as questions and answers."
        };
    }

    public static DatasetShape Read(IList<Column> columns, bool hasText, bool hasParquet, bool gated, bool hasToken) {
        return Read(columns, hasText, hasParquet, gated, hasToken, null, null);
    }

    public static DatasetShape Read(IList<Column> columns, bool hasText, bool hasParquet, bool gated, bool hasToken,
                                    string ask, string answer) {
        if (gated && !hasToken)
            return new DatasetShape { Mark = DataMark.NeedsToken, Why = "This version of Forge cannot open gated datasets. Choose a public dataset." };
        if (!hasParquet) return new DatasetShape { Mark = DataMark.NotForTraining, Why = "Hugging Face has no Parquet files for it." };
        if (!hasText) return new DatasetShape { Mark = DataMark.NotForTraining, Why = "It has no text." };

        var text = new List<string>();
        string chat = null;
        if (columns != null) {
            foreach (var column in columns) {
                if (column == null || !TrainPlan.CanPassName(column.Name)) continue;
                if (column.Type == "string" && !text.Contains(column.Name)) text.Add(column.Name);
                if (column.Name == "messages" && IsChatList(column)) chat = column.Name;
                if (chat == null && column.Name == "conversations" && IsChatList(column)) chat = column.Name;
            }
        }

        // Keep a choice only while both text columns are still there (TR-2.5).
        if (ask != answer && text.Contains(ask) && text.Contains(answer)) return Pair(ask, answer);
        if (chat != null)
            return new DatasetShape { Mark = DataMark.Ready, Kind = "chat", Column = chat, Why = "Forge can use the chat list." };
        foreach (var pair in Pairs) {
            if (text.Contains(pair[0]) && text.Contains(pair[1])) return Pair(pair[0], pair[1]);
        }
        if (text.Contains("text"))
            return new DatasetShape { Mark = DataMark.Ready, Kind = "text", Column = "text", Why = "Forge can use the text column." };
        if (text.Count >= 2)
            return new DatasetShape { Mark = DataMark.NeedsMapping, Why = "Select one column for the question and one for the answer." };
        return new DatasetShape { Mark = DataMark.NotForTraining, Why = "Forge does not know its columns." };
    }
}
