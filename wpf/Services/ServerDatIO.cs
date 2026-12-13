using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace LivelyCraft.Services;

/// <summary>
/// Minecraft 服务器列表文件 <c>servers.dat</c>（未压缩 NBT）的读写。
/// 结构：TAG_Compound{ TAG_List("servers")[ TAG_Compound{ name, ip, icon?, acceptTextures? } ] }。
/// 只关心 name / ip，其它字段（icon / acceptTextures）读取时跳过，写出时补一个 acceptTextures。
/// </summary>
public static class ServerDatIO
{
    private const byte TagEnd = 0;
    private const byte TagByte = 1;
    private const byte TagShort = 2;
    private const byte TagInt = 3;
    private const byte TagLong = 4;
    private const byte TagFloat = 5;
    private const byte TagDouble = 6;
    private const byte TagByteArray = 7;
    private const byte TagString = 8;
    private const byte TagList = 9;
    private const byte TagCompound = 10;
    private const byte TagIntArray = 11;
    private const byte TagLongArray = 12;

    public sealed class ServerRecord
    {
        public string Name { get; set; } = "";
        public string Ip { get; set; } = "";
    }

    public static List<ServerRecord> Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var rootType = reader.ReadByte();
        if (rootType != TagCompound) throw new InvalidDataException("servers.dat 的根标签不是 TAG_Compound。");
        ReadString(reader); // 根节点名一般为空

        var servers = new List<ServerRecord>();
        while (true)
        {
            var type = reader.ReadByte();
            if (type == TagEnd) break;
            var name = ReadString(reader);
            if (type == TagList && string.Equals(name, "servers", StringComparison.Ordinal))
            {
                var elementType = reader.ReadByte();
                var count = ReadInt(reader);
                for (var i = 0; i < count; i++)
                {
                    if (elementType == TagCompound)
                    {
                        var record = ReadServerCompound(reader);
                        if (record is not null) servers.Add(record);
                    }
                    else
                    {
                        SkipPayload(reader, elementType);
                    }
                }
                continue;
            }
            SkipPayload(reader, type);
        }
        return servers;
    }

    public static void Write(string path, IEnumerable<ServerRecord> servers)
    {
        var list = servers.ToList();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        // 先完整写入临时文件再原子替换：写到一半崩溃 / 磁盘满时不会留下半截 servers.dat
        // 让游戏读取时解析失败（甚至清空服务器列表）。
        var tmp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(TagCompound);
                WriteString(writer, ""); // 根节点名

                writer.Write(TagList);
                WriteString(writer, "servers");
                writer.Write(TagCompound); // 元素类型
                WriteInt(writer, list.Count);
                foreach (var server in list)
                {
                    writer.Write(TagString);
                    WriteString(writer, "name");
                    WriteString(writer, server.Name ?? "");

                    writer.Write(TagString);
                    WriteString(writer, "ip");
                    WriteString(writer, server.Ip ?? "");

                    writer.Write(TagByte);
                    WriteString(writer, "acceptTextures");
                    writer.Write((byte)1);

                    writer.Write(TagEnd); // 该服务器 compound 结束
                }

                writer.Write(TagEnd); // 根 compound 结束
                writer.Flush();
            }

            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            throw;
        }
    }

    private static ServerRecord? ReadServerCompound(BinaryReader reader)
    {
        string? name = null;
        string? ip = null;
        while (true)
        {
            var type = reader.ReadByte();
            if (type == TagEnd) break;
            var tagName = ReadString(reader);
            if (type == TagString)
            {
                var value = ReadString(reader);
                if (string.Equals(tagName, "name", StringComparison.Ordinal)) name = value;
                else if (string.Equals(tagName, "ip", StringComparison.Ordinal)) ip = value;
            }
            else
            {
                SkipPayload(reader, type);
            }
        }

        if (string.IsNullOrWhiteSpace(ip)) return null;
        return new ServerRecord
        {
            Name = string.IsNullOrWhiteSpace(name) ? ip! : name!,
            Ip = ip!.Trim(),
        };
    }

    private static void SkipPayload(BinaryReader reader, byte type)
    {
        switch (type)
        {
            case TagByte:
                reader.ReadByte();
                break;
            case TagShort:
                reader.ReadBytes(2);
                break;
            case TagInt:
            case TagFloat:
                reader.ReadBytes(4);
                break;
            case TagLong:
            case TagDouble:
                reader.ReadBytes(8);
                break;
            case TagByteArray:
                reader.ReadBytes(ReadInt(reader));
                break;
            case TagString:
                ReadString(reader);
                break;
            case TagList:
                var elementType = reader.ReadByte();
                var count = ReadInt(reader);
                for (var i = 0; i < count; i++) SkipPayload(reader, elementType);
                break;
            case TagCompound:
                while (true)
                {
                    var innerType = reader.ReadByte();
                    if (innerType == TagEnd) break;
                    ReadString(reader);
                    SkipPayload(reader, innerType);
                }
                break;
            case TagIntArray:
                reader.ReadBytes(ReadInt(reader) * 4);
                break;
            case TagLongArray:
                var length = ReadInt(reader);
                reader.ReadBytes(checked(length * 8));
                break;
            default:
                throw new InvalidDataException($"未知的 NBT 标签类型：{type}");
        }
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = ReadUShort(reader);
        var bytes = reader.ReadBytes(length);
        return DecodeModifiedUtf8(bytes);
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = EncodeModifiedUtf8(value);
        if (bytes.Length > ushort.MaxValue)
        {
            throw new InvalidDataException(
                $"字符串过长：编码后 {bytes.Length} 字节，超过 NBT 的上限 65535 字节（{(value.Length > 32 ? value[..32] + "…" : value)}）。");
        }
        WriteUShort(writer, (ushort)bytes.Length);
        writer.Write(bytes);
    }

    /// <summary>
    /// 按 Java 的「modified UTF-8」（CESU-8）编码：NUL 写作 C0 80，
    /// 辅助平面字符由代理对拆成两个三字节序列，与标准 UTF-8 不同。
    /// </summary>
    private static byte[] EncodeModifiedUtf8(string value)
    {
        var output = new List<byte>(value.Length);
        foreach (var c in value)
        {
            if (c == '\0')
            {
                output.Add(0xC0);
                output.Add(0x80);
            }
            else if (c < 0x80)
            {
                output.Add((byte)c);
            }
            else if (c < 0x800)
            {
                output.Add((byte)(0xC0 | (c >> 6)));
                output.Add((byte)(0x80 | (c & 0x3F)));
            }
            else
            {
                output.Add((byte)(0xE0 | (c >> 12)));
                output.Add((byte)(0x80 | ((c >> 6) & 0x3F)));
                output.Add((byte)(0x80 | (c & 0x3F)));
            }
        }
        return output.ToArray();
    }

    /// <summary>按 Java 的「modified UTF-8」解码；非法字节用替换字符代替，避免读取时抛异常。</summary>
    private static string DecodeModifiedUtf8(ReadOnlySpan<byte> bytes)
    {
        var builder = new StringBuilder(bytes.Length);
        var i = 0;
        while (i < bytes.Length)
        {
            var b = bytes[i];
            if (b < 0x80)
            {
                builder.Append((char)b);
                i++;
            }
            else if ((b & 0xE0) == 0xC0 && i + 1 < bytes.Length)
            {
                // 含 NUL 的特殊写法 C0 80
                builder.Append((char)(((b & 0x1F) << 6) | (bytes[i + 1] & 0x3F)));
                i += 2;
            }
            else if ((b & 0xF0) == 0xE0 && i + 2 < bytes.Length)
            {
                // 代理对按其两个三字节序列分别还原，拼回 UTF-16 即得到原字符
                builder.Append((char)(((b & 0x0F) << 12) | ((bytes[i + 1] & 0x3F) << 6) | (bytes[i + 2] & 0x3F)));
                i += 3;
            }
            else
            {
                builder.Append('\uFFFD');
                i++;
            }
        }
        return builder.ToString();
    }

    private static int ReadInt(BinaryReader reader)
        => BinaryPrimitives.ReadInt32BigEndian(reader.ReadBytes(4));

    private static void WriteInt(BinaryWriter writer, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        writer.Write(buffer);
    }

    private static ushort ReadUShort(BinaryReader reader)
        => BinaryPrimitives.ReadUInt16BigEndian(reader.ReadBytes(2));

    private static void WriteUShort(BinaryWriter writer, ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        writer.Write(buffer);
    }
}
