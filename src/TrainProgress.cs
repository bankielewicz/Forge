// One line from the trainer. A null result leaves the line for the log (TR-3.6).
using System;
using System.Globalization;
using System.Text.Json;

public class TrainEnd {
    public string State, Kind, Cause, Remedy;

    public TrainEnd(string state, string kind, string cause, string remedy) {
        State = state;
        Kind = kind;
        Cause = cause;
        Remedy = remedy;
    }
}

public class TrainProgress {
    public string Event, Phase, Adapter, Kind, Text;
    public string Cause, Remedy;
    public int Step, Of;
    public double Loss;
    public long GpuMiB = -1;        // -1 for a reading the trainer left out
    public double Seconds = -1;

    const int Version = 1, MaxErrorChars = 300;
    const string Unknown = "The cause is not known.";
    const string CheckLog = "Check the last lines of the log.";
    static readonly string[] PhaseFields = { "forge", "event", "phase" };
    static readonly string[] StepFields = { "forge", "event", "step", "of", "loss", "gpuMiB", "seconds" };
    static readonly string[] DoneFields = { "forge", "event", "adapter", "loss" };
    static readonly string[] ErrorFields = { "forge", "event", "kind", "text" };

    public static TrainProgress Parse(string line) {
        return Parse(line, false);
    }

    public static TrainProgress Parse(string line, bool standardError) {
        if (standardError || string.IsNullOrEmpty(line) || line.IndexOf('{') < 0) return null;
        try {
            using (var doc = JsonDocument.Parse(line)) {
                var data = doc.RootElement;
                int version;
                if (data.ValueKind != JsonValueKind.Object || !Whole(data, "forge", out version) || version != Version) return null;
                var result = new TrainProgress();
                result.Event = ReadText(data, "event");
                return result.ReadFields(data) ? result : null;
            }
        } catch (JsonException) { return null; }
        catch (ArgumentException) { return null; }          // bad Unicode in the line
        catch (InvalidOperationException) { return null; }  // bad Unicode in an escape
    }

    // The first key is forge. Skip new fields after it, but no event has a list or an object.
    static bool InOrder(JsonElement data, string[] names) {
        int previous = -1;
        foreach (var field in data.EnumerateObject()) {
            var type = field.Value.ValueKind;
            if (type == JsonValueKind.Array || type == JsonValueKind.Object) return false;
            int index = Array.IndexOf(names, field.Name);
            if (previous < 0 && index != 0) return false;
            if (index < 0) continue;
            if (index <= previous) return false;
            previous = index;
        }
        return true;
    }

    static string ReadText(JsonElement data, string name) {
        JsonElement value;
        return data.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
    }

    static bool Whole(JsonElement data, string name, out int number) {
        JsonElement value;
        number = 0;
        return data.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number);
    }

    static bool Number(JsonElement value, out double number) {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number)
            && !double.IsNaN(number) && !double.IsInfinity(number);
    }

    bool ReadFields(JsonElement data) {
        if (Event == "phase") {
            Phase = ReadText(data, "phase");
            return InOrder(data, PhaseFields) && (Phase == "load" || Phase == "train" || Phase == "save");
        }
        if (Event == "error") {
            string kind = ReadText(data, "kind");
            Text = ReadText(data, "text");
            if (!InOrder(data, ErrorFields) || kind == null || Text == null) return false;
            Text = CleanErrorText(Text);
            SetError(kind);
            return true;
        }
        JsonElement value;
        if (!data.TryGetProperty("loss", out value) || !Number(value, out Loss)) return false;
        if (Event == "done") {
            Adapter = ReadText(data, "adapter");
            return InOrder(data, DoneFields) && !string.IsNullOrEmpty(Adapter);
        }
        if (Event != "step" || !InOrder(data, StepFields)) return false;
        if (!Whole(data, "step", out Step) || !Whole(data, "of", out Of) || Step < 1 || Step > Of) return false;
        if (data.TryGetProperty("gpuMiB", out value)
            && (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out GpuMiB) || GpuMiB < 0)) return false;
        if (data.TryGetProperty("seconds", out value) && (!Number(value, out Seconds) || Seconds < 0)) return false;
        return true;
    }

    static string CleanErrorText(string text) {
        text = text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        int count = 0;
        for (int i = 0; i < text.Length; i++) {
            // The trainer counts a Unicode pair once. Keep both halves together.
            if (!char.IsLowSurrogate(text[i]) && ++count > MaxErrorChars) return text.Substring(0, i);
        }
        return text;
    }

    // Keep the text from the trainer separate from the cause and the remedy on the page (TR-3.8).
    void SetError(string kind) {
        Kind = kind;
        if (kind == "gpu-memory") {
            Cause = "The GPU memory was full.";
            Remedy = "Close programs that use the GPU, or select a smaller model.";
        } else if (kind == "no-gpu") {
            Cause = "PyTorch finds no GPU.";
            Remedy = "Check that PyTorch can use your NVIDIA GPU.";
        } else if (kind == "no-rows") {
            Cause = "The data has too few usable rows for one step.";
            Remedy = "Check the columns or select another dataset.";
        } else if (kind == "missing-file") {
            Cause = "A file is missing.";
            Remedy = "Download the missing model or data files again.";
        } else if (kind == "disk") {
            Cause = "The disk is full.";
            Remedy = "Free space on the disk and try again.";
        } else {
            Kind = "other";
            Cause = Unknown;
            Remedy = CheckLog;
        }
    }

    public static TrainEnd End(int exitCode, TrainProgress last) {
        return End(exitCode, last, 0);
    }

    public static TrainEnd End(int exitCode, TrainProgress last, int step) {
        if (exitCode == 0 && last != null && last.Event == "done") return new TrainEnd("done", null, null, null);
        if (exitCode == 1 && last != null && last.Event == "error") {
            string cause = last.Cause;
            if (last.Kind == "gpu-memory" && step > 0)
                cause = "The run stopped at step " + step.ToString(CultureInfo.InvariantCulture) + ": the GPU memory was full.";
            return new TrainEnd("failed", last.Kind, cause, last.Remedy);
        }
        // Exit 2 has no event. The trainer gives the reason on the standard error.
        if (exitCode == 2 && last == null)
            return new TrainEnd("failed", "arguments", "The arguments are wrong.", "Check the message from the trainer in the log.");
        return new TrainEnd("not known", null, Unknown, CheckLog);
    }
}
