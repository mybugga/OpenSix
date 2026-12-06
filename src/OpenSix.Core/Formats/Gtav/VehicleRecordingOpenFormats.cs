using System.Globalization;
using System.Numerics;
using System.Text;

namespace OpenSix.Core.Formats.Gtav;

/// <summary>
/// The OpenIV 4.1 openFormats text for GTA V vehicle recordings (.ovr, "Version 1 30"). Export and import reproduce
/// <c>CFiveVehicleRecordingExportWorker</c> and <c>CFiveVehicleRecordingImportWorker</c> with their x87 arithmetic,
/// so the text matches OpenIV's, including where its seven-digit text loses detail. Import differs on purpose: OpenIV floors
/// every quantized value, so each export and import drifts down a step; OpenSix rounds to the nearest step instead, which
/// makes its own round trips keep velocities, axes, steering and pedals exactly.
/// </summary>
public static partial class VehicleRecordingOpenFormats
{
    const string Header = "Version 1 30";

    static readonly string[] Fields =
        ["Time", "Position", "Velocity", "Right", "Top", "SteeringAngle", "GasPedalPower", "BreakPedalPower", "UseHandBrake"];

    // The 80-bit constants of CVehicleRecordingItem's velocity and axis accessors.
    static readonly X87 VelocityScale = X87.Extended(0x3FF6, 0xF001E124CA441950);
    static readonly X87 VelocityQuantum = X87.Extended(0x4007, 0x888777079E59F2BB);
    static readonly X87 AxisScale = X87.Extended(0x3FF8, 0x810203FADC35BDAB);

    // The quantized fields have few values, so their text is cached by the stored bits.
    static readonly string?[] Velocities = new string?[65536];
    static readonly string?[] Axes = new string?[256];
    static readonly string?[] Steering = new string?[256];
    static readonly string?[] Pedals = new string?[256];

    public static string? DescriptorExtension(string path) =>
        VehicleRecording.IsVehicleRecordingName(path) ? ".ovr" : null;

    public static string? ResourceExtension(string path) =>
        path.EndsWith(".ovr", StringComparison.OrdinalIgnoreCase) ? ".yvr" : null;

    /// <summary>OpenIV writes this format with its ASCII encoding, without a byte order mark.</summary>
    public static Encoding TextEncoding => Encoding.ASCII;

    public static string Export(byte[] yvr) => ToText(VehicleRecording.Load(yvr));

    public static void Export(byte[] yvr, string destinationPath)
    {
        string text = Export(yvr);
        string destination = Path.GetFullPath(destinationPath);
        string pending = Path.Combine(Path.GetDirectoryName(destination)!, $".opensix-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(pending, text, TextEncoding);
            File.Move(pending, destination, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    /// <summary>Rebuilds a YVR from a descriptor, with the vtable value OpenIV writes into new resources.</summary>
    public static byte[] Import(string path) => FromText(File.ReadAllText(path)).Save();

    public static string ToText(VehicleRecording recording)
    {
        var text = new StringBuilder(Header).Append("\r\n");
        if (recording.Items.Count == 0)
            return text.ToString();
        text.Append("{\r\n");
        foreach (var item in recording.Items)
        {
            text.Append("\tItem\r\n\t{\r\n");
            Line(text, "Time", item.Time.ToString(CultureInfo.InvariantCulture));
            Line(text, "Position", Vector(FormatFloat(item.Position.X), FormatFloat(item.Position.Y), FormatFloat(item.Position.Z)));
            Line(text, "Velocity", Vector(Velocity(item.VelocityX), Velocity(item.VelocityY), Velocity(item.VelocityZ)));
            Line(text, "Right", Vector(Axis(item.RightX), Axis(item.RightY), Axis(item.RightZ)));
            Line(text, "Top", Vector(Axis(item.TopX), Axis(item.TopY), Axis(item.TopZ)));
            Line(text, "SteeringAngle", Steering[(byte)item.SteeringAngle] ??= FormatFloat(Quotient(item.SteeringAngle, 20)));
            Line(text, "GasPedalPower", Pedals[(byte)item.GasPedalPower] ??= FormatFloat(Quotient(item.GasPedalPower, 100)));
            Line(text, "BreakPedalPower", Pedals[(byte)item.BrakePedalPower] ??= FormatFloat(Quotient(item.BrakePedalPower, 100)));
            Line(text, "UseHandBrake", item.HandBrake == 1 ? "true" : "false");
            text.Append("\t}\r\n");
        }
        return text.Append("}\r\n").ToString();
    }

    public static VehicleRecording FromText(string text)
    {
        var recording = new VehicleRecording();
        foreach (var item in Parse(text))
        {
            if (item.Name != "Item" || item.Words.Length != 1 || item.Children == null)
                throw item.Error("Expected an Item block.");
            var fields = new Dictionary<string, Node>(StringComparer.Ordinal);
            foreach (var field in item.Children)
            {
                if (field.Children != null || Array.IndexOf(Fields, field.Name) < 0)
                    throw field.Error($"Unexpected vehicle recording property '{field.Name}'.");
                if (!fields.TryAdd(field.Name, field))
                    throw field.Error($"The item repeats {field.Name}.");
            }
            Node Field(string name) => fields.GetValueOrDefault(name) ?? throw item.Error($"The item is missing {name}.");

            var velocity = Vector3Value(Field("Velocity"));
            var right = Vector3Value(Field("Right"));
            var top = Vector3Value(Field("Top"));
            recording.Items.Add(new VehicleRecordingItem(TimeValue(Field("Time")),
                (short)NearestVelocity(velocity.X), (short)NearestVelocity(velocity.Y), (short)NearestVelocity(velocity.Z),
                (sbyte)Nearest(right.X, 127), (sbyte)Nearest(right.Y, 127), (sbyte)Nearest(right.Z, 127),
                (sbyte)Nearest(top.X, 127), (sbyte)Nearest(top.Y, 127), (sbyte)Nearest(top.Z, 127),
                (sbyte)Nearest(FloatValue(Field("SteeringAngle")), 20), (sbyte)Nearest(FloatValue(Field("GasPedalPower")), 100),
                (sbyte)Nearest(FloatValue(Field("BreakPedalPower")), 100), BoolValue(Field("UseHandBrake")) ? (byte)1 : (byte)0,
                Vector3Value(Field("Position"))));
        }
        return recording;
    }

    static void Line(StringBuilder text, string name, string value) => text.Append("\t\t").Append(name).Append(' ').Append(value).Append("\r\n");

    static string Vector(string x, string y, string z) => $"{x} {y} {z}";

    static string Velocity(short value) => Velocities[(ushort)value] ??= FormatFloat(Product(value, VelocityScale));

    static string Axis(sbyte value) => Axes[(byte)value] ??= FormatFloat(Product(value, AxisScale));

    /// <summary>The accessors' <c>FILD</c> and multiply by an 80-bit constant, stored to a single.</summary>
    static float Product(int value, X87 factor) => X87.Integer(value).Multiply(factor, AmbientPrecision).ToSingle();

    static float Quotient(int value, int divisor) => X87.Integer(value).Divide(X87.Integer(divisor), AmbientPrecision).ToSingle();

    /// <summary><c>SetVelocityVector</c>'s scaling (the single times an 80-bit constant), rounded to the nearest step.</summary>
    static long NearestVelocity(float value) => Nearest(X87.Single(value).Multiply(VelocityQuantum, AmbientPrecision), short.MaxValue);

    /// <summary>The other setters' scaling (the single times a single constant), rounded to the nearest step.</summary>
    static long Nearest(float value, int factor) =>
        Nearest(X87.Single(value).Multiply(X87.Integer(factor), AmbientPrecision), sbyte.MaxValue);

    /// <summary>
    /// Rounds ties to even. Where rounding up would pass the stored type's maximum but OpenIV's floor would not, the floor
    /// is kept, so a full-scale value such as 1.0 on an axis still stores 127.
    /// </summary>
    static long Nearest(X87 scaled, long maximum)
    {
        long nearest = Truncation(scaled.RoundToInteger());
        long floor = Truncation(scaled.Floor());
        return nearest > maximum && floor <= maximum ? floor : nearest;
    }

    // Delphi's Floor returns Integer(Trunc(x)); Trunc faults outside the Int64 range.
    static long Truncation(BigInteger value) => value >= long.MinValue && value <= long.MaxValue
        ? (int)(long)value
        : throw new InvalidDataException("A vehicle recording value is out of range.");

    static uint TimeValue(Node node)
    {
        string text = node.Value;
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.StartsWith('$');
        var digits = hex ? text.AsSpan(text[0] == '$' ? 1 : 2) : text.AsSpan();
        return uint.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out uint time)
            ? time : throw node.Error($"Expected a time in milliseconds, found '{text}'.");
    }

    static bool BoolValue(Node node) => node.Value switch
    {
        "true" => true,
        "false" => false,
        _ => throw node.Error($"Expected true or false, found '{node.Value}'."),
    };

    static float FloatValue(Node node) => Number(node, node.Value);

    static Vector3 Vector3Value(Node node) => node.Words.Length >= 4
        ? new(Number(node, node.Words[1]), Number(node, node.Words[2]), Number(node, node.Words[3]))
        : throw node.Error($"{node.Name} requires three numbers.");

    static float Number(Node node, string text) =>
        TryParseSingle(text, out float value) ? value : throw node.Error($"Expected a number, found '{text}'.");

    sealed record Node(string[] Words, int Line)
    {
        public string Name => Words[0];
        public string Value => Words.Length == 2 ? Words[1] : throw Error($"{Name} requires one value.");
        public List<Node>? Children { get; set; }
        public InvalidDataException Error(string message) => new($"Line {Line}. {message}");
    }

    /// <summary>Reads the items under the version header; an empty recording has no block at all.</summary>
    static List<Node> Parse(string text)
    {
        var root = new Node([], 0);
        var frames = new Stack<Node>();
        Node? current = null;
        bool header = false;
        int number = 0;
        foreach (string original in text.Split('\n'))
        {
            number++;
            string line = original.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;
            if (!header)
            {
                if (line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is not ["Version", "1", "30"])
                    throw new InvalidDataException($"Expected a {Header} openFormats vehicle recording.");
                current = root;
                header = true;
                continue;
            }

            int start = 0;
            for (int i = 0; i <= line.Length; i++)
            {
                if (i < line.Length && line[i] is not ('{' or '}'))
                    continue;
                string field = line[start..i].Trim();
                if (field.Length != 0)
                {
                    if (!frames.TryPeek(out var parent))
                        throw new InvalidDataException($"Line {number}. Unexpected text outside the vehicle recording block.");
                    current = new Node(field.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), number);
                    parent.Children!.Add(current);
                }
                if (i < line.Length && line[i] == '{')
                {
                    if (current == null || current.Children != null || frames.Count >= 2)
                        throw new InvalidDataException($"Line {number}. Unexpected block.");
                    current.Children = [];
                    frames.Push(current);
                    current = null;
                }
                else if (i < line.Length && line[i] == '}')
                {
                    if (!frames.TryPop(out _))
                        throw new InvalidDataException($"Line {number}. Unexpected closing brace.");
                    current = null;
                }
                start = i + 1;
            }
        }
        if (!header || frames.Count != 0)
            throw new InvalidDataException("The vehicle recording descriptor is incomplete.");
        return root.Children ?? [];
    }
}
