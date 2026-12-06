using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenSix.Core.Formats.Gta6;

public sealed partial class Gta6ScriptDecompiler
{
    sealed partial class FunctionLifter
    {
        static readonly string[] Compares = ["==", "!=", ">", ">=", "<", "<="];

        string Arg(int slot) => slot == 0 && hasThis ? "this" : "arg_" + slot.ToString(CultureInfo.InvariantCulture);
        static string Local(int slot) => "local_" + slot.ToString(CultureInfo.InvariantCulture);
        static string HexOffset(int offset) => offset.ToString("X", CultureInfo.InvariantCulture);

        static ScriptExpr Field(ScriptExpr target, int offset, string prefix = "f_") => new MemberExpr(target, prefix + HexOffset(offset));
        static ScriptExpr PlainField(ScriptExpr target, int offset) => Field(target, offset);
        static ScriptExpr RawField(ScriptExpr pointer, int offset) => pointer is UnaryExpr { Operator: "&" } address
            ? new MemberExpr(address.Operand, "f_" + HexOffset(offset))
            : new MemberExpr(pointer, "f_" + HexOffset(offset), "->");

        /// <summary>*p, or x itself for p = &x.</summary>
        static ScriptExpr Deref(ScriptExpr pointer) => pointer is UnaryExpr { Operator: "&" } address ? address.Operand : new UnaryExpr("*", pointer);
        static ScriptExpr Part(ScriptExpr value, int offset) => new MemberExpr(value, "f_" + HexOffset(offset), memory: false);

        /// <summary>A module's statics (per thread, opcodes 90-97 and their wide forms) or globals (451-459, 504).</summary>
        ScriptExpr Static(int import, uint offset, string prefix)
        {
            string module = import == 0 ? "" : (import < script.Imports.Count ? Identifier(owner.ModuleName(script.Imports[import].NameHash)) : "import" + import) + ".";
            return new NameExpr(module + prefix + offset.ToString("X", CultureInfo.InvariantCulture), simple: false, memory: true);
        }

        ScriptExpr Constant(long value, int size = 4)
        {
            string? name = size == 4 && value is < -0xFFFF or > 0xFFFF ? owner.names?.Module((uint)value) : null;
            return new ConstantExpr(value, size, name);
        }

        void Binary(string op, bool isFloat = false)
        {
            var right = Pop();
            var left = Pop();
            if (isFloat)
            {
                left.HintFloat();
                right.HintFloat();
            }
            Push(new BinaryExpr(op, left, right, isFloat));
        }

        void Unary(string op, bool isFloat = false)
        {
            var value = Pop();
            if (isFloat)
                value.HintFloat();
            Push(new UnaryExpr(op, value));
        }

        void Cast(string type, bool fromFloat = false)
        {
            var value = Pop();
            if (fromFloat)
                value.HintFloat();
            Push(new CastExpr(type, value));
        }

        void Function(string name, int arguments, int resultSlots = 1, bool isFloat = false)
        {
            var values = PopEntries(arguments);
            if (isFloat)
                values.ForEach(value => value.HintFloat());
            Push(new CallExpr(name, values, effects: false), resultSlots);
        }

        /// <summary>A call's result goes on the stack, or the call becomes a statement when it returns nothing.</summary>
        void Result(ScriptExpr call, int slots)
        {
            if (slots <= 0)
                Emit(new ExprStmt(call));
            else
                Push(call, slots);
        }

        void Store(ScriptExpr target, ScriptExpr value, string? variable = null)
        {
            variable ??= (target as NameExpr)?.Name;
            Emit(new AssignStmt(target, value), variable, writesMemory: variable == null);
        }

        void StoreLocal(string name, ScriptExpr value) => Store(new NameExpr(name), value, name);

        void Branch(ScriptExpr condition)
        {
            current.Condition = condition;
        }

        void LiftInstruction(int index)
        {
            var instruction = Code[index];
            int op = instruction.Opcode;
            switch (op)
            {
                // ---- arguments and locals ----
                case 1: Push(new NameExpr(Arg(ops[0]))); break;
                case >= 2 and <= 6: Push(new NameExpr(Arg(op - 2))); break;
                case 7 or 8: Push(new NameExpr(Arg(ops[0])), Math.Max(1, (int)ops[1])); break;
                case 9: StoreLocal(Arg(ops[0]), Pop()); break;
                case 10: StoreLocal(Arg(ops[0]), PopValue(Math.Max(1, (int)ops[1]))); break;
                case 11: Push(new UnaryExpr("&", new NameExpr(Arg(ops[0])))); break;
                case 12: Push(new NameExpr(Local(ops[0]))); break;
                case >= 13 and <= 19: Push(new NameExpr(Local(op - 13))); break;
                case 20 or 21: Push(new NameExpr(Local(ops[0])), Math.Max(1, (int)ops[1])); break;
                case 22: Push(new UnaryExpr("&", new NameExpr(Local(ops[0])))); break;
                case 23: StoreLocal(Local(ops[0]), Pop()); break;
                case >= 24 and <= 30: StoreLocal(Local(op - 24), Pop()); break;
                case 31: StoreLocal(Local(ops[0]), PopValue(Math.Max(1, (int)ops[1]))); break;
                case 32: Tee(Local(ops[0]), 1); break;
                case 393: Push(new NameExpr(Local(U16(0)))); break;
                case 394: Push(new NameExpr(Local(U16(0))), Math.Max(1, U16(2))); break;
                case 395: Push(new UnaryExpr("&", new NameExpr(Local(U16(0))))); break;
                case 396: StoreLocal(Local(U16(0)), Pop()); break;
                case 397: StoreLocal(Local(U16(0)), PopValue(Math.Max(1, U16(2)))); break;
                case 490: Push(new NameExpr(Arg(ops[0])), 2); break;
                case 491: StoreLocal(Arg(ops[0]), PopValue(2)); break;
                case 492: Push(new NameExpr(Local(ops[0])), 2); break;
                case 493: StoreLocal(Local(ops[0]), PopValue(2)); break;
                case 494: Tee(Local(ops[0]), 2); break;

                // ---- constants ----
                case >= 33 and <= 42: Push(Constant(op - 33)); break;
                case 43: Push(Constant(-1)); break;
                case 44: Push(new FloatExpr(1f)); break;
                case 45: Push(Constant(ops[0])); break;
                case 46: Push(Constant(I32(0))); break;
                case 47: Push(new CallExpr("typeof", [new TextExpr(owner.TypeName(U32(0)))], effects: false)); break;
                case 48: Push(Constant(BinaryPrimitives.ReadInt64LittleEndian(ops), 8)); break;
                case 49:
                    for (int i = 0; i < 4; i++)
                        Push(Constant(ops[i]));
                    break;
                case 50:
                    for (int i = 0; i < 4; i++)
                        Push(Constant(I32(4 * i)));
                    break;
                case 51: Push(new BinaryExpr("<<", Constant(1), Constant(ops[0]))); break;
                case 52: Push(owner.DataString(U32(0))); break;
                case 98:
                {
                    int width = WidthHint(index);
                    Push(new NameExpr("const_" + ops[0].ToString(CultureInfo.InvariantCulture), simple: false), Math.Max(1, width), elastic: width == 0);
                    break;
                }
                case 489: Push(new CallExpr("new Vector3", [new FloatExpr(F32(0)), new FloatExpr(F32(4)), new FloatExpr(F32(8))], effects: false), 2); break;
                case 528: Push(new TextExpr("default"), 2); break;

                // ---- stack ----
                case 53: Duplicate(1); break;
                case 54: Duplicate(Math.Max(1, (int)ops[0])); break;
                case 55: Pick((sbyte)ops[0]); break;
                case 128 or 523 or 524: Discard(1); break;
                case 129: Discard(ops[0]); break;
                case 130: Rotate(ops[0]); break;
                case 472: AddressOfStack(ops[0]); break;
                case 249: DereferenceDeep(ops[0]); break;
                case 143: ReplaceDeep(ops[0], value => new CallExpr("payload", [value], effects: false)); break;

                // ---- fields of objects (payload at +8), of the +24 form, through pointers and of values on the stack ----
                case >= 56 and <= 60 or 62: Push(Field(Pop(), ops[0])); break;
                case 61 or 63: Push(Field(new NameExpr("this"), ops[0])); break;
                case 64: Push(Field(Pop(), ops[0]), SlotsOf(ops[1])); break;
                case 65: Push(new UnaryExpr("&", Field(Pop(), ops[0]))); break;
                case >= 66 and <= 71: Push(Field(Pop(), ops[0], "f24_")); break;
                case 72: Push(Field(Pop(), ops[0], "f24_"), SlotsOf(ops[1])); break;
                case >= 73 and <= 78: Push(Part(PopValue(Math.Max(1, (int)ops[0])), ops[1])); break;
                case 79: Push(Part(PopValue(Math.Max(1, (int)ops[0])), ops[1]), SlotsOf(ops[2])); break;
                case >= 80 and <= 84 or 86: Push(RawField(Pop(), ops[0])); break;
                case 85 or 87: Push(RawField(new NameExpr("this"), ops[0])); break;
                case 88: Push(RawField(Pop(), ops[0]), SlotsOf(ops[1])); break;
                case 89: Push(new BinaryExpr("+", Pop(), Constant(ops[0]))); break;
                case >= 403 and <= 408: Push(Field(Pop(), U16(0))); break;
                case 409: Push(Field(Pop(), U16(0)), SlotsOf(U16(2))); break;
                case 410: Push(new UnaryExpr("&", Field(Pop(), U16(0)))); break;
                case >= 411 and <= 416: Push(Part(PopValue(Math.Max(1, U16(0))), U16(2))); break;
                case 417: Push(Part(PopValue(Math.Max(1, U16(0))), U16(2)), SlotsOf(U16(4))); break;
                case >= 418 and <= 423: Push(RawField(Pop(), U16(0))); break;
                case 424: Push(RawField(Pop(), U16(0)), SlotsOf(U16(2))); break;
                case 425: Push(new BinaryExpr("+", Pop(), Constant(U16(0)))); break;
                case 495: Push(Field(Pop(), ops[0]), 2); break;
                case 497: Push(Field(Pop(), ops[0], "f24_"), 2); break;
                case 499: Push(RawField(Pop(), ops[0]), 2); break;
                case 503: Push(Part(PopValue(Math.Max(1, (int)ops[0])), ops[1]), 2); break;

                case >= 99 and <= 103: StoreField(PlainField, ops[0], 1); break;
                case 104: StoreField(PlainField, ops[0], SlotsOf(ops[1])); break;
                case 105 or 106: StoreField(PlainField, ops[0], Math.Max(1, (int)ops[1])); break;
                case >= 107 and <= 111: StoreField((target, offset) => Field(target, offset, "f24_"), ops[0], 1); break;
                case 112: StoreField((target, offset) => Field(target, offset, "f24_"), ops[0], SlotsOf(ops[1])); break;
                case >= 113 and <= 117: StoreField(RawField, ops[0], 1); break;
                case 118: StoreField(RawField, ops[0], SlotsOf(ops[1])); break;
                case 119 or 120: StoreField(RawField, ops[0], Math.Max(1, (int)ops[1])); break;
                case >= 434 and <= 438: StoreField(PlainField, U16(0), 1); break;
                case 439: StoreField(PlainField, U16(0), SlotsOf(U16(2))); break;
                case >= 440 and <= 444: StoreField(RawField, U16(0), 1); break;
                case 445: StoreField(RawField, U16(0), SlotsOf(U16(2))); break;
                case 496: StoreField(PlainField, ops[0], 2); break;
                case 498: StoreField((target, offset) => Field(target, offset, "f24_"), ops[0], 2); break;
                case 500: StoreField(RawField, ops[0], 2); break;

                case 261: Emit(new ExprStmt(new UnaryExpr("++", Field(Pop(), ops[0]), effects: true, postfix: true))); break;
                case 262: Emit(new ExprStmt(new UnaryExpr("++", RawField(Pop(), ops[0]), effects: true, postfix: true))); break;
                case 268: Emit(new ExprStmt(new UnaryExpr("--", Field(Pop(), ops[0]), effects: true, postfix: true))); break;
                case 269: Emit(new ExprStmt(new UnaryExpr("--", RawField(Pop(), ops[0]), effects: true, postfix: true))); break;

                // ---- statics and globals of this module and imported ones ----
                case >= 90 and <= 95: Push(Static(ops[0], ops[1], "static_")); break;
                case 96: Push(Static(ops[0], ops[1], "static_"), SlotsOf(ops[2])); break;
                case 97: Push(new UnaryExpr("&", Static(ops[0], ops[1], "static_"))); break;
                case >= 121 and <= 124: Store(Static(ops[0], ops[1], "static_"), Pop()); break;
                case 125: Store(Static(ops[0], ops[1], "static_"), PopValue(SlotsOf(ops[2]))); break;
                case >= 426 and <= 431: Push(Static(ops[0], U32(1), "static_")); break;
                case 432: Push(Static(ops[0], U32(1), "static_"), SlotsOf(U16(5))); break;
                case 433: Push(new UnaryExpr("&", Static(ops[0], U32(1), "static_"))); break;
                case >= 446 and <= 449: Store(Static(ops[0], U32(1), "static_"), Pop()); break;
                case 450: Store(Static(ops[0], U32(1), "static_"), PopValue(SlotsOf(U16(5)))); break;
                case 501: Push(Static(ops[0], U32(1), "static_"), 2); break;
                case 502: Store(Static(ops[0], U32(1), "static_"), PopValue(2)); break;
                case >= 451 and <= 456: Push(Static(ops[0], U32(1), "global_")); break;
                case 457: Push(Static(ops[0], U32(1), "global_"), SlotsOf(U16(5))); break;
                case 458: Push(new UnaryExpr("&", Static(ops[0], U32(1), "global_"))); break;
                case 459: Store(Static(ops[0], U32(1), "global_"), PopValue(SlotsOf(U16(5)))); break;
                case 504: Push(Static(ops[0], U32(1), "global_"), 2); break;

                // ---- calls ----
                case 126: Push(new TextExpr(owner.ImportedFunctionName(ops[0], (int)U32(1)))); break;
                case 127 or 400:
                {
                    var (target, name, _) = owner.VirtualCall(U32(0), op == 127 ? ops[4] : U16(4), Pop());
                    Push(new MemberExpr(target, name, memory: false));
                    break;
                }
                case 401: Push(new TextExpr(owner.BuiltInMethodName(ops[1], ops[0]))); break;
                case 133 or 134:
                    CallScript(index, ops[0], op == 134 ? U16(1) : (int)U32(1));
                    break;
                case 135 or 136 or 137 or 399: CallVirtual(index, op); break;
                case 138: CallBuiltIn(index, ops[1], ops[0], create: 0); break;
                case 367: CallBuiltIn(index, ops[1], ops[0], create: 1); break;
                case 369: CallBuiltIn(index, ops[1], ops[0], create: 2); break;
                case 139: CallNative(); break;
                case 140:
                {
                    var values = PopEntries(Math.Max(1, U16(0)), true);
                    Result(new CallExpr("Invoke", values.Skip(1).ToList(), values[0]), U16(2));
                    break;
                }
                case 505: Emit(new ReturnStmt(new CallExpr("tailcall", [new TextExpr("0x" + BinaryPrimitives.ReadUInt64LittleEndian(ops).ToString("X", CultureInfo.InvariantCulture))]))); break;

                // ---- objects, arrays, boxing ----
                case 141: Push(TypeTest(Pop(), owner.TypeName(U32(0)), ops[4])); break;
                case 142: Push(TypeTest(Pop(), BuiltInName(ops[0]), ops[1])); break;
                case 147: Push(new CallExpr("new " + BuiltInName(ops[0]) + "[]", [Pop()])); break;
                case 379: Push(new CallExpr("new " + owner.TypeName(U32(0)) + "[]", [Pop()])); break;
                case 149: Push(new CallExpr("box<" + BuiltInName(ops[0]) + ">", [PopValue(SlotsOf(BuiltInValueSize(ops[0])))])); break;
                case 150: Push(new CallExpr("box<" + owner.TypeName(U32(0)) + ">", [PopValue(owner.ValueSize(U32(0)) is int size and > 0 ? SlotsOf(size) : 1)])); break;
                case 151: NewObject(owner.TypeName(U32(0)), ops[4]); break;
                case 152: Push(new CallExpr("new Task", [])); break;
                case 153: Push(new CallExpr("new " + owner.TypeName(U32(0)), [])); break;
                case 368: StackStruct(ops[0], ops[1]); break;
                case 402: StackStruct(U16(0), ops[2]); break;
                case 370: Push(new CastExpr(BuiltInName(ops[0]), Pop()), SlotsOf(BuiltInValueSize(ops[0]))); break;
                case 371:
                {
                    int? valueSize = owner.ValueSize(U32(0));
                    int width = valueSize is int known and > 0 ? SlotsOf(known) : WidthHint(index);
                    Push(new CallExpr("unbox<" + owner.TypeName(U32(0)) + ">", [Pop()]), Math.Max(1, width), elastic: width == 0);
                    break;
                }
                case 372: Push(new CallExpr("payload", [Pop()], effects: false)); break;
                case 373: ReplaceDeep(ops[1], value => new CallExpr("box<" + BuiltInName(ops[0]) + ">", [new UnaryExpr("*", value)])); break;
                case 374: ReplaceDeep(ops[4], value => new CallExpr("box<" + owner.TypeName(U32(0)) + ">", [new UnaryExpr("*", value)])); break;
                case 375:
                {
                    var value = PopValue(owner.ValueSize(U32(0)) is int stored and > 0 ? SlotsOf(stored) : 1);
                    Store(Deref(Pop()), value);
                    break;
                }
                case 376:
                {
                    var value = PopValue(SlotsOf(BuiltInValueSize(ops[0])));
                    Store(Deref(Pop()), value);
                    break;
                }
                case 377: Store(Deref(Pop()), new TextExpr("default")); break;
                case 378: Function("memeq", 2); break;
                case 380:
                {
                    var data = Pop();
                    Emit(new ExprStmt(new CallExpr("InitializeArray", [Pop(), data])));
                    break;
                }
                case 381 or 460: Push(new MemberExpr(Pop(), "Length")); break;
                case >= 382 and <= 386 or 154: ElementLoad(1); break;
                case 387: ElementLoad(WidthHint(index)); break;
                case 155:
                {
                    var element = Pop();
                    Push(new UnaryExpr("&", new MemberExpr(Pop(), "", index: element)));
                    break;
                }
                case >= 388 and <= 391 or 148: ElementStore(1); break;
                case 392: ElementStore(Math.Max(1, (int)ops[0])); break;
                case 471:
                {
                    var element = Pop();
                    Push(new UnaryExpr("&", new MemberExpr(Pop(), "", index: element)));
                    break;
                }
                case 470: Push(new CallExpr("stackalloc", [Pop()])); break;

                // ---- memory through pointers ----
                case >= 237 and <= 242: Push(Deref(Pop())); break;
                case 243: Push(Deref(Pop()), SlotsOf(U16(0))); break;
                case >= 244 and <= 248:
                {
                    var value = Pop();
                    Store(Deref(Pop()), value);
                    break;
                }

                // ---- branches ----
                case 156 or 157: break;
                case 159 or 160 or 161: Branch(ScriptExpr.Not(Pop())); break;
                case 162 or 163 or 164: Branch(Pop()); break;
                case >= 165 and <= 196:
                {
                    int family = op < 173 ? (op - 165) / 4 : 2 + (op - 173) / 6;
                    int member = op < 173 ? (op - 165) % 4 : (op - 173) % 6;
                    bool isFloat = op < 173 ? member >= 2 : member >= 4;
                    var right = Pop();
                    var left = Pop();
                    if (isFloat)
                    {
                        left.HintFloat();
                        right.HintFloat();
                    }
                    Branch(new BinaryExpr(Compares[family], left, right, isFloat));
                    break;
                }
                case 158: current.SwitchValue = Pop(); break;

                // ---- comparisons and selection ----
                case 197 or 198: Push(new BinaryExpr("==", Pop(), Constant(0))); break;
                case 199 or 200: Push(new BinaryExpr("!=", Pop(), Constant(0))); break;
                case >= 201 and <= 204: Binary("==", op >= 203); break;
                case >= 205 and <= 210: Binary(">", op >= 209); break;
                case >= 211 and <= 216: Binary("<", op >= 215); break;
                case >= 217 and <= 220: Binary("!=", op >= 219); break;
                case >= 221 and <= 226: Binary(">=", op >= 225); break;
                case >= 227 and <= 232: Binary("<=", op >= 231); break;
                case 233:
                {
                    var whenTrue = Pop();
                    var whenFalse = Pop();
                    Push(new ConditionalExpr(Pop(), whenTrue, whenFalse));
                    break;
                }
                case 234: Push(new ConditionalExpr(Pop(), Constant(ops[1]), Constant(ops[0]))); break;
                case 235: Push(new ConditionalExpr(Pop(), Constant(I32(4)), Constant(I32(0)))); break;
                case 236:
                    Push(new ConditionalExpr(Pop(), Constant(BinaryPrimitives.ReadInt64LittleEndian(ops.AsSpan(8)), 8),
                        Constant(BinaryPrimitives.ReadInt64LittleEndian(ops), 8)));
                    break;

                // ---- arithmetic ----
                case >= 250 and <= 253: Binary("+", op >= 252); break;
                case >= 254 and <= 257: Binary("-", op >= 256); break;
                case >= 272 and <= 275: Binary("*", op >= 274); break;
                case >= 276 and <= 281: Binary("/", op >= 280); break;
                case >= 282 and <= 287: Binary("%", op >= 286); break;
                case 288 or 289: Binary("&"); break;
                case 290 or 291: Binary("|"); break;
                case 292 or 293: Binary("^"); break;
                case 296 or 297: Binary("<<"); break;
                case 298 or 300: Binary(">>"); break;
                case 299 or 301: Binary(">>>"); break;
                case 294 or 295: Unary("~"); break;
                case >= 302 and <= 305: Unary("-", op >= 304); break;
                case 258: Push(new BinaryExpr("+", Pop(), Constant(1))); break;
                case 265: Push(new BinaryExpr("-", Pop(), Constant(1))); break;
                case 259 or 266: Emit(new ExprStmt(new UnaryExpr(op == 259 ? "++" : "--", new NameExpr(Arg(ops[0])), true, true)), Arg(ops[0]), false); break;
                case 260 or 267: Emit(new ExprStmt(new UnaryExpr(op == 260 ? "++" : "--", new NameExpr(Local(ops[0])), true, true)), Local(ops[0]), false); break;
                case 263 or 270: Push(new UnaryExpr(op == 263 ? "++" : "--", new NameExpr(Arg(ops[0])), true, true)); break;
                case 264 or 271: Push(new UnaryExpr(op == 264 ? "++" : "--", new NameExpr(Local(ops[0])), true, true)); break;
                case 306 or 307: Function("Math.Abs", 1); break;
                case 308: Function("MathF.Abs", 1, isFloat: true); break;
                case 309: Function("MathF.Sqrt", 1, isFloat: true); break;
                case 310: Function("sqr", 1, isFloat: true); break;
                case 311 or 312: Function("ipow", 2); break;
                case 313: Function("MathF.Pow", 2, isFloat: true); break;
                case 314: Function("MathF.Sin", 1, isFloat: true); break;
                case 315: Function("MathF.Asin", 1, isFloat: true); break;
                case 316: Function("MathF.Cos", 1, isFloat: true); break;
                case 317: Function("MathF.Acos", 1, isFloat: true); break;
                case 318: Function("MathF.Tan", 1, isFloat: true); break;
                case 319: Function("MathF.Atan", 1, isFloat: true); break;
                case 320: Function("MathF.Atan2", 2, isFloat: true); break;
                case >= 321 and <= 324: Function("Math.Max", 2); break;
                case 325: Function("MathF.Max", 2, isFloat: true); break;
                case >= 326 and <= 329: Function("Math.Min", 2); break;
                case 330: Function("MathF.Min", 2, isFloat: true); break;
                case 331: Function("MathF.Round", 1, isFloat: true); break;
                case 332: Function("MathF.Floor", 1, isFloat: true); break;
                case 333: Function("MathF.Ceiling", 1, isFloat: true); break;
                case 334 or 335: Function("Math.Clamp", 3); break;
                case 336: Function("Math.Clamp", 3, isFloat: true); break;
                case 337: Function("lerp", 3, isFloat: true); break;
                case 338 or 339: Function("Math.Sign", 1); break;
                case 340: Function("MathF.Sign", 1, isFloat: true); break;
                case 341 or 342: Cast("sbyte"); break;
                case 343 or 344: Cast("byte"); break;
                case 345 or 346: Cast("short"); break;
                case 347 or 348: Cast("ushort"); break;
                case 350: Cast("int", fromFloat: true); break;
                case 351: Cast("int"); break;
                case 353: Cast("long"); break;
                case 354: Cast("long", fromFloat: true); break;
                case 355: Cast("long"); break;
                case 356: Cast("ulong"); break;
                case >= 357 and <= 361: Cast("float"); break;
                case >= 362 and <= 365: Cast("double"); break;
                case 366: Cast("double", fromFloat: true); break;

                // ---- vectors (16 bytes, two slots) ----
                case 473: Vector("+"); break;
                case 474: Vector("-"); break;
                case 475: Vector("*"); break;
                case 476: Vector("/"); break;
                case 477: Function("Vector.Min", 4, 2); break;
                case 478: Function("Vector.Max", 4, 2); break;
                case 479: Function("Vector.Clamp", 6, 2); break;
                case 480: Function("Vector.Lerp", 6, 2); break;
                case 481:
                {
                    var vector = PopValue(2);
                    var scale = Pop();
                    scale.HintFloat();
                    Push(new BinaryExpr("*", vector, scale, true), 2);
                    break;
                }
                case 482: Function("Vector.MultiplyAdd", 6, 2); break;
                case 483: Function("Vector.Dot", 4); break;
                case 484: Function("Vector.Normalize", 2, 2); break;
                case 485: Function("new Vector", 1, 2, isFloat: true); break;
                case 486: Function("Vector.Dot3", 4); break;
                case 487: Function("Vector.Normalize3", 2, 2); break;
                case 488: Function("new Vector3", 3, 2, isFloat: true); break;

                // ---- returns ----
                case 144: Return(null); break;
                case 145: Return(Pop()); break;
                case 146: Return(ops[0] == 0 ? null : PopValue(ops[0])); break;

                // Prologues (their frame is in the function's header), no-ops, padding and the change notifications
                // the VM sends before stores (461-469: they leave the stack alone).
                case 131 or 132 or 398 or 0 or 349 or 352 or 515 or 521 or 525 or 526:
                case >= 461 and <= 469:
                case >= 507 and <= 514 or >= 516 and <= 520 or 522 or 527 or 529:
                    break;

                default:
                    Emit(new LineStmt("/* " + Gta6ScriptOpcodes.Name(op) + " " + Convert.ToHexString(ops, 0, instruction.Length - 2) + " */"));
                    break;
            }
        }

        void Return(ScriptExpr? value)
        {
            // Values left under the result are dropped; any with effects still run.
            for (int i = 0; i < stack.Count; i++)
                if (stack[i].Value.HasEffects)
                    body.Add(new ExprStmt(stack[i].Value));
            stack.Clear();
            body.Add(new ReturnStmt(value));
        }

        void Tee(string name, int slots)
        {
            var value = PopValue(slots);
            StoreLocal(name, value);
            Push(new NameExpr(name), slots);
        }

        void Duplicate(int slots)
        {
            var values = TakeEntries(slots);
            Save(values);
            for (int copy = 0; copy < 2; copy++)
                foreach (var value in values)
                    Push(value.Value, value.Slots);
        }

        /// <summary>Gives values taken off the stack that are not simple a temporary each, in order, so they can be used
        /// twice or moved without changing what runs when.</summary>
        void Save(List<Entry> values)
        {
            foreach (var value in values)
                if (!value.Value.IsSimple)
                {
                    var temp = NewTemp();
                    Emit(new AssignStmt(temp, value.Value), temp.Name, false);
                    value.Value = temp;
                }
        }

        void PushAll(List<Entry> values)
        {
            foreach (var value in values)
                Push(value.Value, value.Slots);
        }

        /// <summary>Copies the slot <paramref name="depth"/> slots down (1 = the top).</summary>
        void Pick(int depth)
        {
            int index = EntryAtDepth(depth);
            if (index < 0)
            {
                Issue("pick " + depth.ToString(CultureInfo.InvariantCulture) + " reaches below the stack");
                Push(new NameExpr("__stack_empty"));
                return;
            }
            Push(Materialize(index));
        }

        /// <summary>The stack entry holding the slot <paramref name="depth"/> slots down, or -1.</summary>
        int EntryAtDepth(int depth)
        {
            int seen = 0;
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                seen += stack[i].Slots;
                if (seen >= depth)
                    return i;
            }
            return -1;
        }

        void ReplaceDeep(int depth, Func<ScriptExpr, ScriptExpr> change)
        {
            int index = EntryAtDepth(Math.Max(1, depth));
            if (index < 0)
            {
                Issue("an operand reaches below the stack");
                return;
            }
            stack[index].Value = change(stack[index].Value);
        }

        void DereferenceDeep(int depth) => ReplaceDeep(depth, value => new UnaryExpr("*", value));

        /// <summary>Opcode 472 pushes the address of a value still on the stack (passed by reference).</summary>
        void AddressOfStack(int depth)
        {
            int index = EntryAtDepth(Math.Max(1, depth));
            if (index < 0)
            {
                Issue("an address reaches below the stack");
                Push(new NameExpr("__stack_empty"));
                return;
            }
            var value = Materialize(index);
            if (value is not NameExpr)
            {
                var temp = NewTemp();
                body.Add(new AssignStmt(temp, value));
                stack[index].Value = value = temp;
            }
            Push(new UnaryExpr("&", value));
        }

        void Discard(int slots)
        {
            foreach (var value in PopEntries(slots))
                if (value.HasEffects)
                    Emit(new ExprStmt(value));
        }

        /// <summary>Opcode 130 moves the top slot down under the <paramref name="slots"/> − 1 below it.</summary>
        void Rotate(int slots)
        {
            if (slots <= 1)
                return;
            for (int i = 0; i < stack.Count; i++)
                Materialize(i);
            var top = TakeEntries(1);
            var below = TakeEntries(slots - 1);
            PushAll(top);
            PushAll(below);
        }

        void StoreField(Func<ScriptExpr, int, ScriptExpr> field, int offset, int slots)
        {
            var value = PopValue(slots);
            var target = Pop();
            Store(field(target, offset), value);
        }

        void ElementLoad(int slots)
        {
            var element = Pop();
            var array = Pop();
            Push(new MemberExpr(array, "", index: element), Math.Max(1, slots), elastic: slots == 0);
        }

        void ElementStore(int slots)
        {
            var value = PopValue(slots);
            var element = Pop();
            var array = Pop();
            Store(new MemberExpr(array, "", index: element), value);
        }

        void Vector(string op)
        {
            var right = PopValue(2);
            var left = PopValue(2);
            Push(new BinaryExpr(op, left, right, true), 2);
        }

        static ScriptExpr TypeTest(ScriptExpr value, string type, int flags) =>
            (flags & 2) != 0 ? new BinaryExpr("as", value, new TextExpr(type)) : new CastExpr(type, value);

        /// <summary>Opcode 151: a new object, twice (one for the constructor call that follows), under the
        /// <paramref name="count"/> − 1 slots of constructor arguments already pushed.</summary>
        void NewObject(string type, int count)
        {
            var arguments = count > 1 ? TakeEntries(count - 1) : [];
            Save(arguments);
            var temp = NewTemp();
            Emit(new AssignStmt(temp, new CallExpr("new " + type, [])), temp.Name, false);
            Push(temp);
            Push(temp);
            PushAll(arguments);
        }

        /// <summary>Opcodes 368 and 402: a zeroed value of <paramref name="slots"/> slots and its address, under the
        /// <paramref name="count"/> − 1 slots of constructor arguments already pushed.</summary>
        void StackStruct(int slots, int count)
        {
            var arguments = count > 1 ? TakeEntries(count - 1) : [];
            Save(arguments);
            var temp = NewTemp();
            Emit(new AssignStmt(temp, new TextExpr("default")), temp.Name, false);
            Push(temp, Math.Max(1, slots));
            Push(new UnaryExpr("&", temp));
            PushAll(arguments);
        }

        /// <summary>How many slots the next instruction takes off the stack, for a value whose width the instruction
        /// pushing it does not give (a struct array element, a constant blob); 0 when it can't tell.</summary>
        int WidthHint(int index)
        {
            if (index + 1 >= end)
                return 0;
            var next = Code[index + 1];
            var saved = (byte[])ops.Clone();
            Read(next);
            int width = next.Opcode switch
            {
                31 or 10 => ops[1],
                397 => U16(2),
                491 or 493 or 494 or 502 => 2,
                >= 73 and <= 79 or 503 => ops[0],
                >= 411 and <= 417 => U16(0),
                125 => SlotsOf(ops[2]),
                450 or 459 => SlotsOf(U16(5)),
                104 or 112 or 118 => SlotsOf(ops[1]),
                392 => ops[0],
                368 => ops[1] - 1,
                402 => ops[2] - 1,
                439 or 445 => SlotsOf(U16(2)),
                23 or >= 24 and <= 30 or 396 or 9 or 128 => 1,
                _ => 0,
            };
            Array.Copy(saved, ops, ops.Length);
            return width;
        }

        /// <summary>Whether the instruction after a call takes a value off the stack (when the callee can't be measured).</summary>
        bool NextTakesValue(int index) => index + 1 < end && Code[index + 1].Opcode is >= 23 and <= 32 or 9 or 10 or 128 or 129 or 145
            or >= 159 and <= 164 or >= 197 and <= 232 or 396 or 397 or >= 99 and <= 103 or >= 250 and <= 305;

        void CallScript(int index, int import, int offset)
        {
            var signature = owner.Signature(import, offset);
            string name = owner.ImportedFunctionName(import, offset);
            int parameters, resultSlots;
            if (signature is { } known)
                (parameters, resultSlots) = known;
            else
            {
                // The module isn't available: take what the stack holds and guess the result from the next instruction.
                parameters = Depth;
                resultSlots = NextTakesValue(index) ? 1 : 0;
                name += " /*?*/";
            }
            Result(new CallExpr(name, PopEntries(parameters, true)), resultSlots);
        }

        /// <summary>Opcodes 135-137 and 399 call slot n of a declaring type's virtual table (a script type id, or a
        /// built-in class for 137) on the object under the arguments; the callee's return decides the results.</summary>
        void CallVirtual(int index, int op)
        {
            int arguments = Math.Max(1, (int)ops[0]);
            uint type = op switch { 135 or 399 => U32(1), 136 => (uint)U16(1), _ => 0x80000000u | ops[1] };
            int slot = op switch { 135 => ops[5], 399 => U16(5), 136 => ops[3], _ => ops[2] };
            var values = PopEntries(arguments, true);
            var (target, name, resultSlots) = owner.VirtualCall(type, slot, values[0]);
            Result(new CallExpr(name, values.Skip(1).ToList(), target), resultSlots ?? (NextTakesValue(index) ? 1 : 0));
        }

        /// <summary>Opcode 138 calls method n of a built-in class; 367 and 369 also create the object (a reference or a
        /// value) and leave it, passing it to the constructor as <c>this</c>.</summary>
        void CallBuiltIn(int index, int classIndex, int methodIndex, int create)
        {
            var method = owner.natives.BuiltIn(classIndex, methodIndex);
            string className = BuiltInName(classIndex);
            string methodName = method?.Name ?? "method_" + methodIndex.ToString(CultureInfo.InvariantCulture);
            int arguments = method is { Arguments: >= 0 } ? method.Arguments : -1;
            if (create > 0)
            {
                // The object goes under the arguments; the constructor takes it as its first argument.
                var values = PopEntries(Math.Max(0, arguments < 0 ? Depth : arguments - 1), true);
                int width = create == 2 ? SlotsOf(BuiltInValueSize(classIndex)) : 1;
                Push(new CallExpr("new " + className, values), width);
                return;
            }
            int resultSlots = method switch
            {
                { Results: >= 0 } => method.Results,
                { ReturnType: 0x80000013 } => 0,
                { ReturnType: 0x80000015 } => 2,
                null => NextTakesValue(index) ? 1 : 0,
                _ => 1,
            };
            var popped = PopEntries(arguments < 0 ? Depth : arguments, true);
            ScriptExpr call;
            if (IsStatic(classIndex, methodName) || popped.Count == 0)
                call = new CallExpr(className + "." + methodName, popped);
            else if (methodName.StartsWith("get_", StringComparison.Ordinal) && popped.Count == 1)
                call = new MemberExpr(popped[0], methodName[4..], memory: true);
            else
                call = new CallExpr(methodName, popped.Skip(1).ToList(), popped[0]);
            Result(call, resultSlots);
        }

        /// <summary>Built-in methods called as Class.Method(args) rather than on their first argument.</summary>
        static bool IsStatic(int classIndex, string method)
        {
            if (classIndex is 36 or 45 or 71 || method.StartsWith("op_", StringComparison.Ordinal))
                return true;
            if (classIndex == 20)
                return method is "Copy" or "CreateInstance";
            return method is "GetTypeFromHandle" or "Concat" or "Format" or "IsNullOrEmpty" or "IsNullOrWhiteSpace" or "Copy" or "CreateInstance"
                or "Combine" or "Remove" or "CreateDelegate" or "WhenAll" or "WhenAny" or "FromResult" or "Run" or "get_CompletedTask" or "get_None"
                or "CreateLinkedTokenSource" or "GetNames" or "GetValues" or "IsDefined" or "ToObject" or "GetUnderlyingType" or "TryParse"
                or "Parse" or "NewGuid" or "IsNaN" or "IsInfinity" or "IsPositiveInfinity" or "IsNegativeInfinity";
        }

        /// <summary>When a native's parameter list adds up to its argument slots (vectors and entity handles take two), a
        /// value of unknown width among the arguments takes its parameter's width.</summary>
        void FitArguments(Gta6ScriptNative? native, int arguments)
        {
            if (native == null || native.Parameters.Length == 0 || !stack.Any(entry => entry.Elastic))
                return;
            var widths = native.Parameters.Split(',').Select(parameter => ParameterSlots(parameter.Trim())).ToList();
            if (widths.Sum() != arguments)
                return;
            int index = stack.Count - 1;
            for (int p = widths.Count - 1; p >= 0 && index >= 0; p--, index--)
            {
                var entry = stack[index];
                if (entry.Elastic)
                {
                    entry.Slots = widths[p];
                    entry.Elastic = false;
                }
                else if (entry.Slots != widths[p])
                    return;
            }
        }

        static int ParameterSlots(string parameter)
        {
            string type = parameter.Split(' ', 2)[0];
            return type is "Vec3" or "Vector3" or "Guid" or "Entity" or "Ped" or "Vehicle" or "Object" ? 2 : 1;
        }

        void CallNative()
        {
            uint rva = U32(0);
            int arguments = ops[4], resultSlots = ops[5];
            var native = owner.natives.Find(rva);
            owner.nativeCalls++;
            if (native?.Name != null)
                owner.namedNativeCalls++;
            FitArguments(native, arguments);
            var values = PopEntries(arguments, true);
            if (native != null && native.Parameters.Length > 0)
            {
                var parameters = native.Parameters.Split(',');
                if (parameters.Length == values.Count)
                    for (int i = 0; i < values.Count; i++)
                        if (parameters[i].TrimStart().StartsWith("float", StringComparison.Ordinal))
                            values[i].HintFloat();
            }
            string name = native?.DisplayName ?? "native_" + rva.ToString("X", CultureInfo.InvariantCulture);
            Result(new CallExpr(name, values), resultSlots);
        }
    }

    /// <summary>A method name by case-sensitive joaat, or <c>method_hash</c>.</summary>
    string MethodName(uint hash) => names?.Method(hash) is { } name ? Identifier(name.TrimStart('.')) : "method_" + hash.ToString("X8", CultureInfo.InvariantCulture);

    string BuiltInMethodName(int classIndex, int methodIndex) =>
        BuiltInName(classIndex) + "." + (natives.BuiltIn(classIndex, methodIndex)?.Name ?? "method_" + methodIndex.ToString(CultureInfo.InvariantCulture));

    /// <summary>Opcode 52 pushes a string object stored in the data section; shown as a literal when it decodes as text.</summary>
    ScriptExpr DataString(uint offset)
    {
        var data = script.DataSection;
        string fallback = "data_" + offset.ToString("X", CultureInfo.InvariantCulture);
        if ((long)offset + 0x28 > data.Length)
            return new TextExpr(fallback);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)(offset + 8)..]);
        uint elementSize = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)(offset + 16)..]);
        int start = (int)offset + 0x28;
        if (elementSize is 1 or 2 && length <= 4096 && (long)start + length * elementSize <= data.Length)
        {
            string value = elementSize == 1 ? Encoding.UTF8.GetString(data.Slice(start, (int)length)) : Encoding.Unicode.GetString(data.Slice(start, (int)length * 2));
            if (value.All(c => c >= ' ' || c is '\n' or '\r' or '\t') && !value.Contains('\uFFFD'))
                return new TextExpr("\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"");
        }
        return new TextExpr(fallback);
    }
}
