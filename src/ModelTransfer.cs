// The record of one part of a model, and the exact files of that model. Nothing here opens a path or a file. The caller gives
// the place, the file ID and the open stream of a stopped part, and no record permits a move, a change or a deletion.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

// The exact form of each value. An error names the field and never the value. The values come as objects, because PowerShell
// turns a list with one text into that text, and 35.5 into a whole number.
static class ModelRule {
    public static readonly Regex Format = Form("ForgeModel2");
    public static readonly Regex Repo = Form(@"(?!.*\.\.)[A-Za-z0-9][A-Za-z0-9._-]{0,95}/[A-Za-z0-9][A-Za-z0-9._-]{0,95}");
    public static readonly Regex Rel = Form(@"(?!.*\.\.)(?=.{1,512}\z)[A-Za-z0-9][A-Za-z0-9._-]*(?:/[A-Za-z0-9][A-Za-z0-9._-]*)*\.[Gg][Gg][Uu][Ff]");
    public static readonly Regex Part = Form(@"(.+)-([0-9]{5})-[Oo][Ff]-([0-9]{5})\.[Gg][Gg][Uu][Ff]");
    public static readonly Regex Group = Form("[A-Za-z0-9][A-Za-z0-9._-]{0,254}");
    public static readonly Regex Commit = Form("(?:[0-9a-f]{40}|[0-9a-f]{64})");
    public static readonly Regex Digest = Form("[0-9a-f]{64}");
    public static readonly Regex Id = Form("[0-9a-f]{32}");
    public static readonly Regex Phase = Form("(?:writing|stable|rejected)");
    // The volume, then the ID of the file on it. Windows gives an ID of only zeros when it has none.
    public static readonly Regex File = Form("(?![0-9a-f]{16}0{32})[0-9a-f]{48}");
    public static readonly Regex Empty = Form("");

    static Regex Form(string form) { return new Regex(@"\A" + form + @"\z", RegexOptions.CultureInvariant); }

    public static string Text(object value, Regex form, string field) {
        var text = value as string;
        if (text == null || !form.IsMatch(text)) throw Refused(field);
        return text;
    }

    public static long Whole(object value, long least, long most, string field) {
        if (!(value is long) || (long)value < least || (long)value > most) throw Refused(field);
        return (long)value;
    }

    public static ArgumentException Refused(string field) { return new ArgumentException("The " + field + " of this model is not exact."); }

    public static string Hash(string text) { return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant(); }
}

// One file, as Hugging Face lists it.
public sealed class ModelFile {
    public string Name { get; }
    public string Rel { get; }
    public long Size { get; }
    public string Sha { get; }

    public ModelFile(object name, object rel, object size, object sha) : this(rel, size, sha) {
        if (!Name.Equals(name)) throw ModelRule.Refused("file name");
    }

    internal ModelFile(object rel, object size, object sha) {
        Rel = ModelRule.Text(rel, ModelRule.Rel, "path");
        Name = Rel.Substring(Rel.LastIndexOf('/') + 1);
        Size = ModelRule.Whole(size, 1, long.MaxValue, "file size");
        Sha = ModelRule.Text(sha, ModelRule.Digest, "file digest");
    }
}

// All files that one choice downloads: each part in its order, and the picture file that Forge chose for them.
public sealed class ModelSet {
    readonly ModelFile[] all;       // the picture file is the last one

    public string Repo { get; }
    public string Revision { get; }
    public string Group { get; }
    public string Digest { get; }

    public ModelSet(object repo, object revision, object group, ModelFile[] files, ModelFile picture) {
        Repo = ModelRule.Text(repo, ModelRule.Repo, "repository");
        Revision = ModelRule.Text(revision, ModelRule.Commit, "commit");
        Group = ModelRule.Text(group, ModelRule.Group, "name");
        if (files == null || files.Length == 0) throw ModelRule.Refused("list of files");
        all = new ModelFile[files.Length + (picture == null ? 0 : 1)];
        files.CopyTo(all, 0);
        if (picture != null) all[files.Length] = picture;

        // On Windows, two names that differ only in case are one file.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var text = new StringBuilder("ForgeModel2\n" + Repo + "\n" + Group + "\n");
        for (int i = 0; i < all.Length; i++) {
            var file = all[i];
            bool part = i < files.Length;
            if (file == null || !names.Add(file.Name) || (part && !InOrder(files, i))) throw ModelRule.Refused("list of files");
            text.Append(part ? "file|" : "picture|").Append(file.Name).Append('|').Append(file.Rel).Append('|');
            text.Append(file.Size.ToString(CultureInfo.InvariantCulture)).Append('|').Append(file.Sha).Append('\n');
        }
        if (picture == null) text.Append("picture|none\n");
        Digest = ModelRule.Hash(text.ToString());
    }

    // A split model has the parts 1 to N of one name, in this order. Any other model is one file.
    static bool InOrder(ModelFile[] files, int index) {
        var part = ModelRule.Part.Match(files[index].Name);
        if (!part.Success) return files.Length == 1;
        return part.Groups[2].Value == (index + 1).ToString("D5", CultureInfo.InvariantCulture) &&
            part.Groups[3].Value == files.Length.ToString("D5", CultureInfo.InvariantCulture) &&
            part.Groups[1].Value.Equals(ModelRule.Part.Match(files[0].Name).Groups[1].Value, StringComparison.OrdinalIgnoreCase);
    }

    // The file with exactly this path in the repository, else null.
    public ModelFile Find(object rel) { return Array.Find(all, file => file.Rel.Equals(rel)); }
}

// One record. Create and Read are the only ways to make it, and both check every value and the values together.
public sealed class ModelMark {
    const int MaxBytes = 4096, OneRead = 1024 * 1024;
    static readonly string[] Names = {
        "Format", "Place", "Repo", "Rel", "Group", "Size", "Sha", "Id", "Phase", "Offset", "Written", "Created", "Revision", "Set", "File", "Prefix"
    };
    static readonly string Nothing = ModelRule.Hash("");

    public string Format { get; }
    public string Place { get; }
    public string Repo { get; }
    public string Rel { get; }
    public string Group { get; }
    public long Size { get; }
    public string Sha { get; }
    public string Id { get; }
    public string Phase { get; }
    public long Offset { get; }
    public long Written { get; }
    public long Created { get; }
    public string Revision { get; }
    public string Set { get; }
    public string File { get; }         // the ID, not a name
    public string Prefix { get; }       // the digest of the first Offset bytes of a stopped part
    public string Json { get; }
    public string Seal { get; }
    public string Text { get; }         // all of the record: Json, a line end and Seal

    ModelMark(object[] values) {
        Format = ModelRule.Text(values[0], ModelRule.Format, "format");
        Place = ModelRule.Text(values[1], ModelRule.Digest, "place");
        Repo = ModelRule.Text(values[2], ModelRule.Repo, "repository");
        var file = new ModelFile(values[3], values[5], values[6]);
        Rel = file.Rel;
        Group = ModelRule.Text(values[4], ModelRule.Group, "name");
        Size = file.Size;
        Sha = file.Sha;
        Id = ModelRule.Text(values[7], ModelRule.Id, "writer ID");
        Phase = ModelRule.Text(values[8], ModelRule.Phase, "phase");

        // A writing record can be older than its file, so it knows no fact of it. Only a full file can be rejected.
        bool writing = Phase == "writing";
        long least = writing ? 0 : 1, most = writing ? 0 : DateTime.MaxValue.Ticks;
        Offset = ModelRule.Whole(values[9], Phase == "rejected" ? Size : 0, writing ? 0 : Size, "offset");
        Written = ModelRule.Whole(values[10], least, most, "time of writing");
        Created = ModelRule.Whole(values[11], least, most, "time of creation");
        Revision = ModelRule.Text(values[12], ModelRule.Commit, "commit");
        Set = ModelRule.Text(values[13], ModelRule.Digest, "set digest");
        File = ModelRule.Text(values[14], writing ? ModelRule.Empty : ModelRule.File, "file ID");

        // Only a stopped part has a digest of its bytes. A full part has the checksum of the whole file to pass.
        bool stopped = Phase == "stable" && Offset < Size;
        Prefix = ModelRule.Text(values[15], stopped ? ModelRule.Digest : ModelRule.Empty, "part digest");
        if (stopped && (Offset == 0) != Prefix.Equals(Nothing)) throw ModelRule.Refused("part digest");

        // No value here has a character that JSON must escape.
        var json = new StringBuilder();
        for (int i = 0; i < Names.Length; i++) {
            json.Append(i == 0 ? "{\"" : ",\"").Append(Names[i]).Append("\":");
            if (values[i] is long) json.Append(((long)values[i]).ToString(CultureInfo.InvariantCulture));
            else json.Append('"').Append((string)values[i]).Append('"');
        }
        Json = json.Append('}').ToString();
        Seal = ModelRule.Hash(Json);
        Text = Json + "\n" + Seal;
    }

    // The record for one file of the set. Only a writing record needs no facts, so only there a missing number counts as 0.
    public static ModelMark Create(ModelSet set, object place, object rel, object id, object phase, object offset, object written, object created,
        object file, object prefix) {
        var member = set == null ? null : set.Find(rel);
        if (member == null) throw ModelRule.Refused("file");
        object none = "writing".Equals(phase) ? (object)0L : null;
        return new ModelMark(new object[] {
            "ForgeModel2", place, set.Repo, member.Rel, set.Group, member.Size, member.Sha, id, phase, offset ?? none, written ?? none, created ?? none,
            set.Revision, set.Digest, file ?? "", prefix ?? ""
        });
    }

    // Takes only the exact bytes that Forge writes. Two texts that look alike are two texts.
    public static ModelMark Read(byte[] bytes) {
        if (bytes != null && bytes.Length <= MaxBytes) {
            try {
                string text = new UTF8Encoding(false, true).GetString(bytes);
                var mark = new ModelMark(Fields(text.Substring(0, text.IndexOf('\n'))));
                if (mark.Text.Equals(text)) return mark;
            } catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException || e is FormatException) { }
        }
        throw new FormatException("This is not the record of a model part.");
    }

    // The values in the order of the names. A missing one stays null, and the rules refuse it.
    static object[] Fields(string line) {
        var values = new object[Names.Length];
        int count = 0;
        using (var doc = JsonDocument.Parse(line)) {
            foreach (var field in doc.RootElement.EnumerateObject()) {
                if (count == Names.Length || field.Name != Names[count]) throw ModelRule.Refused("order of fields");
                values[count++] = field.Value.ValueKind == JsonValueKind.String ? (object)field.Value.GetString() : field.Value.GetInt64();
            }
        }
        return values;
    }

    // Whether this record is about this file of this set, at this place. It says nothing about the bytes on the disk.
    public bool Fits(ModelSet set, object place, object rel) {
        var file = set == null ? null : set.Find(rel);
        return file != null && Place.Equals(place) && Rel.Equals(file.Rel) && Size == file.Size && Sha.Equals(file.Sha) &&
            Repo.Equals(set.Repo) && Group.Equals(set.Group) && Revision.Equals(set.Revision) && Set.Equals(set.Digest);
    }

    // The digest of all bytes of a stopped part. The caller has proved the file behind this stream and gives the stream away: the
    // worker closes it in every case, also when nobody waits for the answer any more. Another length is not the stopped part.
    public static Task<string> HashPrefixAsync(Stream source, long offset, CancellationToken cancel) {
        // Task.Run does not get the token. A worker that never starts would leave the stream open.
        return Task.Run(() => {
            using (source)
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)) {
                if (source.Length != offset) throw Changed();
                var buffer = new byte[OneRead];
                long count = 0;
                int size;
                do {
                    cancel.ThrowIfCancellationRequested();
                    size = source.Read(buffer, 0, buffer.Length);
                    hash.AppendData(buffer, 0, size);
                    count += size;
                } while (size > 0 && count <= offset);
                if (count != offset || source.Length != offset) throw Changed();
                return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }
        });
    }

    static InvalidDataException Changed() { return new InvalidDataException("The length of the part changed."); }
}
