using System.Globalization;
using System.Numerics;
using System.Text;

namespace OpenSix.Core.Formats.Gtav;

public static partial class VehicleRecordingOpenFormats
{
    /// <summary>
    /// OpenIV runs its openFormats workers with the x87 precision control at 24 bits, as Direct3D 9 leaves it after
    /// creating a device, so every multiply, divide and decimal scaling below rounds to a single's significand.
    /// Delphi's <c>TextToFloat</c> alone sets its own extended-precision control word.
    /// </summary>
    const int AmbientPrecision = 24;
    const int ExtendedPrecision = 64;

    static readonly X87 Ten = X87.Integer(10);
    static readonly X87 Eighteen = X87.Integer(BigInteger.Pow(10, 18));
    static readonly X87 SingleLimit = X87.Extended(0x407E, 0xFFC99E3C66FD68D2);

    /// <summary>
    /// Delphi's <c>FloatToStrF(value, ffFixed, 7, 8)</c> as <c>CRage.FloatValue</c> calls it: <c>FloatToDecimal</c>
    /// scales the value to 18 digits through the power-of-ten tables, stores it as BCD and rounds the digit string
    /// half up at seven significant digits or eight decimals. More than seven integer digits switch to the general
    /// scientific form.
    /// </summary>
    public static string FormatFloat(float value)
    {
        if (float.IsNaN(value))
            return "NAN";
        if (float.IsInfinity(value))
            return value > 0 ? "INF" : "-INF";
        var (digits, exponent, negative) = Decimal(value);
        string sign = negative ? "-" : "";
        if (exponent > 7)
            return string.Create(CultureInfo.InvariantCulture,
                $"{sign}{digits[0]}{(digits.Length > 1 ? "." + digits[1..] : "")}E{exponent - 1}");

        var text = new StringBuilder(sign);
        text.Append(exponent <= 0 ? "0" : digits.PadRight(exponent, '0')[..exponent]).Append('.');
        string fraction = exponent >= 0 ? digits.Length > exponent ? digits[exponent..] : "" : new string('0', -exponent) + digits;
        return text.Append(fraction.PadRight(8, '0')[..8]).ToString();
    }

    static (string Digits, int Exponent, bool Negative) Decimal(float value)
    {
        var x = X87.Single(Math.Abs(value));
        if (x.IsZero)
            return ("", 0, false);
        int exponent = (x.BinaryExponent * 0x4D10 >> 16) + 1;
        x = X87.Integer(Power10(x, 18 - exponent, AmbientPrecision).RoundToInteger());
        if (x.CompareTo(Eighteen) >= 0)
        {
            x = x.Divide(Ten, AmbientPrecision);
            exponent++;
        }
        string digits = x.RoundToInteger().ToString(CultureInfo.InvariantCulture).PadLeft(18, '0');

        int cut = exponent + 8;
        if (cut < 0)
            return ("", 0, false);
        cut = Math.Min(cut, 7);
        if (digits[cut] >= '5')
        {
            var rounded = digits.ToCharArray(0, cut);
            int at = cut - 1;
            while (at >= 0 && rounded[at] == '9')
                at--;
            if (at < 0)
                return ("1", exponent + 1, value < 0);
            rounded[at]++;
            return (new string(rounded, 0, at + 1), exponent, value < 0);
        }
        digits = digits[..cut].TrimEnd('0');
        return digits.Length == 0 ? ("", exponent, false) : (digits, exponent, value < 0);
    }

    /// <summary>Delphi's <c>TryStrToFloat</c> for a single: digits accumulate and scale in extended precision.</summary>
    static bool TryParseSingle(string text, out float value)
    {
        value = 0;
        int at = 0;
        while (at < text.Length && text[at] == ' ')
            at++;
        bool negative = at < text.Length && text[at] == '-';
        if (at < text.Length && text[at] is '+' or '-')
            at++;
        int start = at;
        var x = X87.Integer(0);
        int scale = 0;
        for (; at < text.Length && char.IsAsciiDigit(text[at]); at++)
            x = x.Multiply(Ten, ExtendedPrecision).Add(X87.Integer(text[at] - '0'), ExtendedPrecision);
        if (at < text.Length && text[at] == '.')
        {
            for (at++; at < text.Length && char.IsAsciiDigit(text[at]); at++, scale--)
                x = x.Multiply(Ten, ExtendedPrecision).Add(X87.Integer(text[at] - '0'), ExtendedPrecision);
        }
        if (at == start)
            return false;
        if (at < text.Length && text[at] is 'e' or 'E')
        {
            at++;
            bool negativeExponent = at < text.Length && text[at] == '-';
            if (at < text.Length && text[at] is '+' or '-')
                at++;
            int exponent = 0;
            while (at < text.Length && char.IsAsciiDigit(text[at]) && exponent < 500)
                exponent = exponent * 10 + text[at++] - '0';
            scale += negativeExponent ? -exponent : exponent;
        }
        while (at < text.Length && text[at] == ' ')
            at++;
        if (at != text.Length)
            return false;
        x = Power10(x, scale, ExtendedPrecision);
        if (x.CompareTo(SingleLimit) > 0)
            return false;
        value = negative ? -x.ToSingle() : x.ToSingle();
        return true;
    }

    /// <summary><c>System.@Pow10</c>: three table lookups for 10^(n mod 32), 10^(32k) and 10^(512k).</summary>
    static X87 Power10(X87 x, int power, int precision)
    {
        if (power == 0)
            return x;
        int n = Math.Abs(power);
        if (n >= 0x1400)
            throw new InvalidDataException("The decimal exponent is out of range.");
        x = Scale(x, n & 31, power < 0, precision);
        n >>= 5;
        if (n == 0)
            return x;
        if ((n & 15) != 0)
            x = Scale(x, 32 * (n & 15), power < 0, precision);
        n >>= 4;
        return n == 0 ? x : Scale(x, 512 * n, power < 0, precision);
    }

    static X87 Scale(X87 x, int power, bool divide, int precision)
    {
        var factor = X87.Integer(BigInteger.Pow(10, power)).Round(ExtendedPrecision);
        return divide ? x.Divide(factor, precision) : x.Multiply(factor, precision);
    }

    /// <summary>Rounds a positive quotient to the given significand width, ties to even.</summary>
    static (BigInteger Significand, int Exponent) RoundSignificand(BigInteger numerator, BigInteger denominator, int bits)
    {
        int exponent = (int)(numerator.GetBitLength() - denominator.GetBitLength()) - bits;
        while (true)
        {
            var scaledNumerator = exponent >= 0 ? numerator : numerator << -exponent;
            var scaledDenominator = exponent >= 0 ? denominator << exponent : denominator;
            var quotient = BigInteger.DivRem(scaledNumerator, scaledDenominator, out var remainder);
            long length = quotient.GetBitLength();
            if (length != bits)
            {
                exponent += length > bits ? 1 : -1;
                continue;
            }
            int half = (remainder * 2).CompareTo(scaledDenominator);
            if (half > 0 || half == 0 && !quotient.IsEven)
                quotient++;
            if (quotient.GetBitLength() > bits)
            {
                quotient >>= 1;
                exponent++;
            }
            return (quotient, exponent);
        }
    }

    /// <summary>An exact x87 register value, <c>Significand * 2^Exponent</c>.</summary>
    readonly record struct X87(BigInteger Significand, int Exponent)
    {
        public bool IsZero => Significand.IsZero;
        public int BinaryExponent => (int)BigInteger.Abs(Significand).GetBitLength() - 1 + Exponent;

        public static X87 Integer(BigInteger value) => new(value, 0);
        public static X87 Extended(int signAndExponent, ulong significand) => new(significand, signAndExponent - 16383 - 63);

        public static X87 Single(float value)
        {
            int bits = BitConverter.SingleToInt32Bits(value);
            int biased = bits >> 23 & 0xFF;
            long significand = bits & 0x7FFFFF;
            if (biased != 0)
                significand |= 0x800000;
            return new(bits < 0 ? -significand : significand, Math.Max(biased, 1) - 150);
        }

        public X87 Multiply(X87 other, int precision) =>
            Rounded(Significand * other.Significand, BigInteger.One, Exponent + other.Exponent, precision);

        public X87 Divide(X87 other, int precision) =>
            Rounded(Significand * other.Significand.Sign, BigInteger.Abs(other.Significand), Exponent - other.Exponent, precision);

        public X87 Add(X87 other, int precision)
        {
            int exponent = Math.Min(Exponent, other.Exponent);
            return Rounded((Significand << (Exponent - exponent)) + (other.Significand << (other.Exponent - exponent)),
                BigInteger.One, exponent, precision);
        }

        public X87 Round(int precision) => Rounded(Significand, BigInteger.One, Exponent, precision);

        /// <summary>Rounds to the nearest integer, ties to even, as <c>FRNDINT</c> and <c>FBSTP</c> do.</summary>
        public BigInteger RoundToInteger()
        {
            if (Exponent >= 0)
                return Significand << Exponent;
            var divisor = BigInteger.One << -Exponent;
            var quotient = BigInteger.DivRem(BigInteger.Abs(Significand), divisor, out var remainder);
            int half = (remainder * 2).CompareTo(divisor);
            if (half > 0 || half == 0 && !quotient.IsEven)
                quotient++;
            return Significand.Sign < 0 ? -quotient : quotient;
        }

        public BigInteger Floor()
        {
            if (Exponent >= 0)
                return Significand << Exponent;
            var divisor = BigInteger.One << -Exponent;
            return Significand.Sign >= 0 ? Significand / divisor : -((-Significand + divisor - 1) / divisor);
        }

        public int CompareTo(X87 other)
        {
            int exponent = Math.Min(Exponent, other.Exponent);
            return (Significand << (Exponent - exponent)).CompareTo(other.Significand << (other.Exponent - exponent));
        }

        public float ToSingle()
        {
            if (IsZero)
                return 0;
            var rounded = Round(24);
            return (float)Math.ScaleB((double)rounded.Significand, rounded.Exponent);
        }

        static X87 Rounded(BigInteger numerator, BigInteger denominator, int exponent, int precision)
        {
            if (numerator.IsZero)
                return new(0, 0);
            var (significand, shift) = RoundSignificand(BigInteger.Abs(numerator), denominator, precision);
            return new(numerator.Sign < 0 ? -significand : significand, shift + exponent);
        }
    }
}
