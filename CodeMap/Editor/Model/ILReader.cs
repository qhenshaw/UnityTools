using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>One instruction of a method body that refers to a member or type (call, field access, newobj, isinst...).</summary>
    internal struct ILReference
    {
        public OpCode OpCode;
        public MemberInfo Member;
    }

    /// <summary>
    /// A minimal IL reader: walks a method body's bytes and resolves the tokens of instructions that refer to members or
    /// types. Enough to see what a method calls, creates, casts to and which fields it reads or writes, without
    /// Mono.Cecil or Roslyn.
    /// </summary>
    internal static class ILReader
    {
        private static readonly OpCode[] OneByte = new OpCode[0x100];
        private static readonly OpCode[] TwoByte = new OpCode[0x100];

        static ILReader()
        {
            foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (!(field.GetValue(null) is OpCode op)) continue;
                ushort value = unchecked((ushort)op.Value);
                if (value < 0x100) OneByte[value] = op;
                else if ((value & 0xFF00) == 0xFE00) TwoByte[value & 0xFF] = op;
            }
        }

        /// <summary>The member and type references in a method body. Unresolvable tokens are skipped.</summary>
        public static List<ILReference> Read(MethodBase method)
        {
            var result = new List<ILReference>();
            byte[] il;
            try
            {
                il = method.GetMethodBody()?.GetILAsByteArray();
            }
            catch (Exception)
            {
                return result;
            }
            if (il == null) return result;

            Module module = method.Module;
            Type[] typeArgs = null, methodArgs = null;
            try
            {
                if (method.DeclaringType != null && method.DeclaringType.IsGenericType) typeArgs = method.DeclaringType.GetGenericArguments();
                if (method.IsGenericMethod) methodArgs = method.GetGenericArguments();
            }
            catch (Exception)
            {
                // Generic context is only a hint for ResolveMember.
            }

            int pos = 0;
            while (pos < il.Length)
            {
                OpCode op;
                byte b = il[pos++];
                if (b == 0xFE)
                {
                    if (pos >= il.Length) break;
                    op = TwoByte[il[pos++]];
                }
                else
                {
                    op = OneByte[b];
                }

                switch (op.OperandType)
                {
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        pos += 1;
                        break;
                    case OperandType.InlineVar:
                        pos += 2;
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        pos += 8;
                        break;
                    case OperandType.InlineSwitch:
                        if (pos + 4 > il.Length) return result;
                        int count = BitConverter.ToInt32(il, pos);
                        pos += 4 + count * 4;
                        break;
                    case OperandType.InlineField:
                    case OperandType.InlineMethod:
                    case OperandType.InlineTok:
                    case OperandType.InlineType:
                        if (pos + 4 > il.Length) return result;
                        int token = BitConverter.ToInt32(il, pos);
                        pos += 4;
                        MemberInfo member = Resolve(module, token, typeArgs, methodArgs);
                        if (member != null) result.Add(new ILReference { OpCode = op, Member = member });
                        break;
                    default:
                        // InlineI, InlineBrTarget, InlineSig, InlineString, ShortInlineR and anything unknown: 4 bytes.
                        pos += 4;
                        break;
                }
            }
            return result;
        }

        private static MemberInfo Resolve(Module module, int token, Type[] typeArgs, Type[] methodArgs)
        {
            try
            {
                return module.ResolveMember(token, typeArgs, methodArgs);
            }
            catch (Exception)
            {
                try
                {
                    return module.ResolveMember(token);
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }
    }
}
