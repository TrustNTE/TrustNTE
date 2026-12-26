using System.Linq;

namespace TrustNTE.Services.Dps.Local
{
    // 这两个类型原本定义在旧版 V1 解码器 DpsWireCodec.cs 中。V1 引擎及其解码器已整体移除，
    // 但 V2 引擎的 DpsBitReader 仍然通过它们读取 actor 身份，因此单独保留在本文件中。
    // 这里只放「线上格式里的基础数据类型」，不包含任何解码流程。

    /// <summary>UE FName：hardcoded 打包 id 或文本 + 编号。</summary>
    internal sealed class DpsName : IEquatable<DpsName>
    {
        public uint? Hardcoded { get; }
        public string? Text { get; }
        public uint Number { get; }

        private DpsName(uint? hardcoded, string? text, uint number)
        {
            Hardcoded = hardcoded;
            Text = text;
            Number = number;
        }

        public static DpsName FromHardcoded(uint id) => new(id, null, 0);
        public static DpsName FromText(string text, uint number) => new(null, text, number);

        public bool Equals(DpsName? other) =>
            other is not null && Hardcoded == other.Hardcoded &&
            Text == other.Text && Number == other.Number;

        public override bool Equals(object? obj) => obj is DpsName other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Hardcoded, Text, Number);
    }

    /// <summary>
    /// Actor 引用。fields 是 (偏移, 值) 有序数组；判断是否同一 actor 用 Key，不用引用相等。
    /// </summary>
    internal sealed class DpsActorRef : IEquatable<DpsActorRef>
    {
        public byte Flags { get; }
        public DpsName? Name { get; }
        public (int Offset, uint Value)[] Fields { get; }

        public DpsActorRef(byte flags, DpsName? name, (int Offset, uint Value)[] fields)
        {
            Flags = flags;
            Name = name;
            Fields = fields;
        }

        /// <summary>稳定身份串：用于 source/target 归类与聚合归因。</summary>
        public string Key
        {
            get
            {
                if (Name is not null)
                    return $"N:{Name.Hardcoded?.ToString() ?? Name.Text}:{Name.Number}";
                return "F:" + string.Join(",", Fields.Select(f => $"{f.Offset}={f.Value:X8}"));
            }
        }

        public bool Equals(DpsActorRef? other) =>
            other is not null && Flags == other.Flags && Equals(Name, other.Name) &&
            Fields.Length == other.Fields.Length &&
            Fields.Zip(other.Fields).All(p => p.First == p.Second);

        public override bool Equals(object? obj) => obj is DpsActorRef other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Flags, Name, Key);
    }
}
