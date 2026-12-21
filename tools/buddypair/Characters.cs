using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

// Use the installed VibeBuddy library read-only. Never copy its account or service credentials.
sealed class Character
{
    public string Id, Name, Pack, Artwork, Base, Language;
    public bool Made;
    public bool StockVoice { get { return !Made && Pack != null && Id != "robot"; } }
    public override string ToString() { return Name; }
}

sealed class Library
{
    public readonly List<Character> Items = new List<Character>();
    public readonly string CustomVoice;
    readonly Map address;
    public static Map Metadata(string path)
    {
        try { return new JavaScriptSerializer().Deserialize<Map>(File.ReadAllText(path)) ?? new Map(); }
        catch (Exception) { return new Map(); }
    }
    static bool Safe(string id) { return id != null && Regex.IsMatch(id, @"\A[a-zA-Z0-9_-]{1,31}\z"); }
    public Character Find(string id) { return Items.Find(x => x.Id == id); }

    public Library(bool includePersonal = true)
    {
        string installed = Path.Combine(Path.GetDirectoryName(Program.Daemon), "voices");
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VibeBuddy");
        Map settings = includePersonal ? Metadata(Path.Combine(home, "characters.json")) : new Map();
        address = settings.ContainsKey("address") ? settings["address"] as Map : null;
        if (settings.ContainsKey("custom_lender")) CustomVoice = settings["custom_lender"] as string;
        if (Directory.Exists(installed)) {
            foreach (string f in Directory.GetFiles(installed, "*.bin").OrderBy(x => x)) {
                string id = Path.GetFileNameWithoutExtension(f);
                if (!Safe(id) || id == "custom") continue;  // no address variants
                Items.Add(new Character { Id = id, Pack = f, Language = id == "wanwanxiaohe" ? "zh" : "en",
                    Name = id == "robot" ? "Original robot" : id == "wanwanxiaohe" ? "Wanwan Xiaohe" :
                    Char.ToUpperInvariant(id[0]) + id.Substring(1) });
            }
        }
        if (!includePersonal) return;
        string made = Path.Combine(home, "characters");
        if (Directory.Exists(made)) foreach (string dir in Directory.GetDirectories(made).OrderBy(x => x)) {
            string id = Path.GetFileName(dir);
            if (!Safe(id) || Find(id) != null || id == "custom") continue;
            Map meta = Metadata(Path.Combine(dir, "manifest.json"));
            string pack = Path.Combine(dir, "pack.bin"), look = Path.Combine(dir, "look.bin");
            if (!File.Exists(pack) || !meta.ContainsKey("name") || !meta.ContainsKey("base")) continue;
            var model = Find(meta["base"] as string);
            if (!File.Exists(look) && (model == null || !model.StockVoice)) continue;
            Items.Add(new Character { Id = id, Name = Convert.ToString(meta["name"]) + "  (saved)",
                Made = true, Base = model == null ? null : model.Pack, Artwork = File.Exists(look) ? look : null,
                Language = model == null ? "en" : model.Language, Pack = pack });
        }
        string custom = Path.Combine(home, "custom-look.bin");
        if (File.Exists(custom)) Items.Add(new Character { Id = "custom", Name = "Custom artwork", Artwork = custom });
    }

    public static byte[] Read(string file)
    {
        if (file == null || new FileInfo(file).Length > 4 * 1024 * 1024)
            throw new InvalidDataException("Character file missing or too large.");
        return File.ReadAllBytes(file);
    }

    public byte[] Look(Character face)
    {
        if (face.Id == "robot") return null;
        byte[] look = face.Artwork != null ? Read(face.Artwork) :
            new CharacterPack(Read(face.Base ?? face.Pack)).Look;
        if (look == null || look.Length != 6184 || Encoding.ASCII.GetString(look, 0, 4) != "LOOK"
            || look[4] != 48 || look[5] != 64) throw new InvalidDataException("Artwork unavailable.");
        return look;
    }

    public byte[] Build(Character face, Character voice, out string query, out string written)
    {
        query = "";
        written = face.Id;
        if (face.Id == "robot" && face == voice) {
            var robot = Read(face.Pack);
            if (robot.Length <= 1024 || Encoding.ASCII.GetString(robot, 0, 4) != "VBVP"
                || Encoding.ASCII.GetString(robot, 16, 32).TrimEnd('\0') != "robot")
                throw new InvalidDataException("Original robot pack is invalid.");
            return robot;
        }
        if (face != voice && (!voice.StockVoice || face.Id == "robot"))
            throw new InvalidDataException("Select a compatible voice.");
        var pack = new CharacterPack(Read(voice.Pack));
        if (pack.Id != voice.Id) throw new InvalidDataException("Voice ID mismatch.");
        var args = new List<string>();
        if (voice != face) {
            args.Add("lender=" + voice.Id);
            written = "custom";
        }
        string form = address != null && address.ContainsKey(voice.Language) ? address[voice.Language] as string : null;
        if (Safe(form)) {
            string variant = voice.Made ? Path.Combine(Path.GetDirectoryName(voice.Pack), "address", form + ".bin") :
                Path.ChangeExtension(voice.Pack, form + ".bin");
            if (File.Exists(variant)) {
                pack.Address(new CharacterPack(Read(variant)));
                args.Add("address=" + form);
            }
        }
        if (args.Count > 0) query = "?" + String.Join("&", args);
        return pack.Build(written, Look(face));
    }
}

// The VBCP layout and form-of-address rules match desktop/src/character.rs in VibeBuddy 0.6.4.
sealed class CharacterPack
{
    public readonly string Id;
    public readonly byte[] Look;
    sealed class Clip { public byte[] Audio; public int Samples; }
    readonly List<List<Clip>> pools = new List<List<Clip>>();
    static void Require(bool ok) { if (!ok) throw new InvalidDataException("Damaged or unsupported character pack."); }
    static uint Crc(byte[] bytes, int start, int count)
    {
        uint crc = UInt32.MaxValue;
        for (int i = start; i < start + count; ++i) {
            crc ^= bytes[i];
            for (int j = 0; j < 8; ++j) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0U : 0xedb88320U);
        }
        return ~crc;
    }

    public CharacterPack(byte[] data)
    {
        Require(data.Length > 1024 && Encoding.ASCII.GetString(data, 0, 4) == "VBCP" &&
            BitConverter.ToInt32(data, 8) == data.Length - 1024 && data[52] == 1 && data[53] <= 18 &&
            BitConverter.ToInt32(data, 48) == 16000 &&
            BitConverter.ToUInt32(data, 1020) == Crc(data, 0, 1020) &&
            BitConverter.ToUInt32(data, 12) == Crc(data, 1024, data.Length - 1024));
        Id = Encoding.ASCII.GetString(data, 16, 32).TrimEnd('\0');
        int version = BitConverter.ToInt32(data, 4);
        Require(version == 1 || version == 2);
        int end = data.Length;
        if (version == 2) {
            end = BitConverter.ToInt32(data, 1008);
            Require(end >= 1024 && data.Length - end == 6184 && BitConverter.ToInt32(data, 1012) == 6184);
            Look = new byte[6184];
            Array.Copy(data, end, Look, 0, 6184);
        }
        int lines = BitConverter.ToUInt16(data, 54);
        Require(lines <= (version == 2 ? 110 : 111));
        int seen = 0;
        for (int p = 0; p < data[53]; ++p) {
            int first = BitConverter.ToUInt16(data, 56 + p * 4), count = BitConverter.ToUInt16(data, 58 + p * 4);
            Require(first + count <= lines && (count == 0 || first == seen));
            var pool = new List<Clip>();
            for (int n = first; n < first + count; ++n) {
                int pos = BitConverter.ToInt32(data, 128 + n * 8), samples = BitConverter.ToInt32(data, 132 + n * 8);
                Require(pos >= 1024 && pos <= end && samples > 0 && samples <= 2 * (end - pos));
                var audio = new byte[(samples + 1) / 2];
                Array.Copy(data, pos, audio, 0, audio.Length);
                pool.Add(new Clip { Audio = audio, Samples = samples });
                seen++;
            }
            pools.Add(pool);
        }
        Require(seen == lines);
    }
    public void Address(CharacterPack other)
    {
        for (int i = 0; i < Math.Min(pools.Count, other.pools.Count); ++i)
            if (other.pools[i].Count <= pools[i].Count)
                for (int j = 0; j < other.pools[i].Count; ++j) pools[i][j] = other.pools[i][j];
    }

    public byte[] Build(string id, byte[] look)
    {
        int lines = pools.Sum(p => p.Count);
        Require(id.Length > 0 && id.Length <= 31 && lines <= (look == null ? 111 : 110));
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream)) {
            stream.SetLength(1024);
            writer.Write(Encoding.ASCII.GetBytes("VBCP"));
            writer.Write(look == null ? 1 : 2);
            stream.Position = 16;
            writer.Write(Encoding.ASCII.GetBytes(id));
            stream.Position = 48;
            writer.Write(16000);
            writer.Write((byte)1);
            writer.Write((byte)pools.Count);
            writer.Write((ushort)lines);
            int line = 0;
            for (int i = 0; i < pools.Count; ++i) {
                stream.Position = 56 + i * 4;
                writer.Write((ushort)(pools[i].Count == 0 ? 0 : line));
                writer.Write((ushort)pools[i].Count);
                foreach (var clip in pools[i]) {
                    stream.Position = 128 + line++ * 8;
                    writer.Write((int)stream.Length);
                    writer.Write(clip.Samples);
                    stream.Position = stream.Length;
                    writer.Write(clip.Audio);
                }
            }
            if (look != null) {
                stream.Position = stream.Length;
                while (stream.Position % 4 != 0) writer.Write((byte)0);
                stream.Position = 1008;
                writer.Write((int)stream.Length);
                writer.Write(look.Length);
                stream.Position = stream.Length;
                writer.Write(look);
            }
            Require(stream.Length <= 4 * 1024 * 1024);
            stream.Position = 8;
            writer.Write((int)stream.Length - 1024);
            writer.Write(Crc(stream.GetBuffer(), 1024, (int)stream.Length - 1024));
            stream.Position = 1020;
            writer.Write(Crc(stream.GetBuffer(), 0, 1020));
            return stream.ToArray();
        }
    }
}
