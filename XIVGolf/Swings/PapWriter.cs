using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace XIVGolf.Swings;

/// <summary>
/// Writes a fitted swing as a .pap, the game's animation file: a small header, a Havok "binary tagfile" with the
/// animation (uncompressed, the kind animation modding tools import), and a timeline that plays it.
/// </summary>
internal static class PapWriter
{
    /// <summary>Bones left out, as in the game's own emotes: the root, jaw, ears (but a Miqo'te's) and earrings.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal)
    {
        "n_root", "j_ago", "j_mimi_l", "j_mimi_r", "n_ear_a_l", "n_ear_a_r", "n_ear_b_l", "n_ear_b_r",
    };

    /// <param name="skeletonCode">The race code of the file, e.g. 101 for c0101.</param>
    /// <param name="animation">Name of the animation inside the file (at most 31 characters); the game looks it up by this name.</param>
    public static byte[] Write(SwingSkeleton skeleton, FittedSwing swing, float duration, int skeletonCode, string animation)
    {
        if (animation.Length is 0 or > 31)
            throw new ArgumentException("bad animation name", nameof(animation));

        const int infoOffset = 26;
        const int havokOffset = infoOffset + 40;
        var havok = Animation(skeleton, swing, duration);
        var timelineOffset = (havokOffset + havok.Length + 3) & ~3;

        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("pap "u8);
        w.Write(0x00020001); // version
        w.Write((short)1); // animations in this file
        w.Write(skeletonCode);
        w.Write(infoOffset);
        w.Write(havokOffset);
        w.Write(timelineOffset);

        var name = new byte[32];
        Encoding.ASCII.GetBytes(animation, name);
        w.Write(name);
        w.Write((short)0);
        w.Write((short)0); // index of the Havok animation
        w.Write(0);

        w.Write(havok);
        while (stream.Length < timelineOffset)
            w.Write((byte)0);
        WriteTimeline(w, animation, (int)MathF.Round(duration * 30f));
        w.Flush();
        return stream.ToArray();
    }

    /// <summary>The smallest timeline that plays an animation: one actor, one track, one C009 entry.</summary>
    private static void WriteTimeline(BinaryWriter w, string animation, int length)
    {
        // Offsets count from 8 bytes into the item that holds them; the ids and the name follow the last item.
        const int items = 5, first = 12, end = first + 16 + 16 + 28 + 24 + 24, ids = 6;
        const int tmal = first + 16, tmac = tmal + 16, tmtr = tmac + 28, c009 = tmtr + 24;
        w.Write("TMLB"u8);
        w.Write(end + ids + animation.Length + 1);
        w.Write(items);

        w.Write("TMDH"u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)0);
        w.Write((short)length);
        w.Write((short)3);

        w.Write("TMAL"u8);
        w.Write(16);
        w.Write(end - (tmal + 8));
        w.Write(1);

        w.Write("TMAC"u8);
        w.Write(28);
        w.Write((short)2);
        w.Write((short)0);
        w.Write(0);
        w.Write(0);
        w.Write(end + 2 - (tmac + 8));
        w.Write(1);

        w.Write("TMTR"u8);
        w.Write(24);
        w.Write((short)3);
        w.Write((short)0);
        w.Write(end + 4 - (tmtr + 8));
        w.Write(1);
        w.Write(0);

        w.Write("C009"u8);
        w.Write(24);
        w.Write((short)4);
        w.Write((short)0);
        w.Write(length);
        w.Write(0);
        w.Write(end + ids - (c009 + 8));

        w.Write((short)2);
        w.Write((short)3);
        w.Write((short)4);
        w.Write(Encoding.ASCII.GetBytes(animation));
        w.Write((byte)0);
    }

    // ------------------------------------------------------------------ Havok

    /// <summary>
    /// The class table every animation file of the game starts with: "class|version|parent|member:type:class...".
    /// Parents count from 1 in this list, 0 = none.
    /// </summary>
    private static readonly string[] Types =
    {
        "hkRootLevelContainer|0|0|namedVariants:25:hkRootLevelContainerNamedVariant",
        "hkRootLevelContainerNamedVariant|1|0|name:10|className:10|variant:8:hkReferencedObject",
        "hkBaseObject|0|0",
        "hkReferencedObject|0|3|memSizeAndFlags:0|referenceCount:0",
        "hkaAnimationContainer|1|4|skeletons:24:hkaSkeleton|animations:24:hkaAnimation|bindings:24:hkaAnimationBinding|attachments:24:hkaBoneAttachment|skins:24:hkaMeshBinding",
        "hkaSkeleton|3|4|name:10|parentIndices:18|bones:25:hkaBone|referencePose:22|referenceFloats:19|floatSlots:26|localFrames:25:hkaSkeletonLocalFrameOnBone",
        "hkaBone|0|0|name:10|lockTranslation:1",
        "hkaSkeletonLocalFrameOnBone|0|0|localFrame:8:hkLocalFrame|boneIndex:2",
        "hkLocalFrame|0|4",
        "hkaAnimation|3|4|type:2|duration:3|numberOfTransformTracks:2|numberOfFloatTracks:2|extractedMotion:8:hkaAnimatedReferenceFrame|annotationTracks:25:hkaAnnotationTrack",
        "hkaAnimatedReferenceFrame|0|4",
        "hkaAnnotationTrack|0|0|trackName:10|annotations:25:hkaAnnotationTrackAnnotation",
        "hkaAnnotationTrackAnnotation|0|0|time:3|text:10",
        "hkaAnimationBinding|1|4|originalSkeletonName:10|animation:8:hkaAnimation|transformTrackToBoneIndices:18|floatTrackToFloatSlotIndices:18|blendHint:2",
        "hkaBoneAttachment|2|4|originalSkeletonName:10|boneFromAttachment:7|attachment:8:hkReferencedObject|name:10|boneIndex:2",
        "hkaMeshBinding|3|4|mesh:8:hkxMesh|originalSkeletonName:10|name:10|skeleton:8:hkaSkeleton|mappings:25:hkaMeshBindingMapping|boneFromSkinMeshTransforms:23",
        "hkxMesh|1|4|sections:24:hkxMeshSection|userChannelInfos:24:hkxMeshUserChannelInfo",
        "hkxMeshSection|2|4|vertexBuffer:8:hkxVertexBuffer|indexBuffers:24:hkxIndexBuffer|material:8:hkxMaterial|userChannels:24:hkReferencedObject",
        "hkxVertexBuffer|1|4|data:9:hkxVertexBufferVertexData|desc:9:hkxVertexDescription",
        "hkxVertexBufferVertexData|0|0|vectorData:20|floatData:19|uint32Data:18|uint16Data:18|uint8Data:17|numVerts:2|vectorStride:2|floatStride:2|uint32Stride:2|uint16Stride:2|uint8Stride:2",
        "hkxVertexDescription|1|0|decls:25:hkxVertexDescriptionElementDecl",
        "hkxVertexDescriptionElementDecl|2|0|byteOffset:2|type:2|usage:2|byteStride:2|numElements:1",
        "hkxIndexBuffer|1|4|indexType:2|indices16:18|indices32:18|vertexBaseOffset:2|length:2",
        "hkxAttributeHolder|2|4|attributeGroups:25:hkxAttributeGroup",
        "hkxAttributeGroup|0|0|name:10|attributes:25:hkxAttribute",
        "hkxAttribute|1|0|name:10|value:8:hkReferencedObject",
        "hkxMaterial|2|24|name:10|stages:25:hkxMaterialTextureStage|diffuseColor:4|ambientColor:4|specularColor:4|emissiveColor:4|subMaterials:24:hkxMaterial|extraData:8:hkReferencedObject|properties:25:hkxMaterialProperty",
        "hkxMaterialTextureStage|1|0|texture:8:hkReferencedObject|usageHint:2|tcoordChannel:2",
        "hkxMaterialProperty|0|0|key:2|value:2",
        "hkxMeshUserChannelInfo|0|24|name:10|className:10",
        "hkaMeshBindingMapping|0|0|mapping:18",
        "hkaInterleavedUncompressedAnimation|0|10|transforms:22|floats:19",
    };

    private static byte[] Animation(SwingSkeleton sk, FittedSwing swing, float duration)
    {
        var tracks = new List<int>();
        for (var i = 0; i < sk.Bones.Length; i++)
        {
            // iv_ / ya_: bones added by skeleton mods; they stay as the game leaves them.
            if ((!Skipped.Contains(sk.Bones[i]) || (sk.Ears && sk.Bones[i] is ("j_mimi_l" or "j_mimi_r"))) && !sk.Bones[i].StartsWith("iv_", StringComparison.Ordinal) && !sk.Bones[i].StartsWith("ya_", StringComparison.Ordinal))
                tracks.Add(i);
        }

        var t = new TagWriter();
        t.Int(1); // file info: format version 3
        t.Int(3);
        foreach (var type in Types)
            t.Type(type);

        t.Object("hkRootLevelContainer", 1, 0);
        t.Int(1);
        t.Bits(3, 0, 1, 2);
        t.Text("hkaAnimationContainer");
        t.Text("hkaAnimationContainer");
        t.Int(2); // object 2, the container

        t.Object("hkaAnimationContainer", 7, 3, 4);
        t.Int(1);
        t.Int(4); // animations: object 4
        t.Int(1);
        t.Int(3); // bindings: object 3

        t.Object("hkaAnimationBinding", 7, 2, 3, 4);
        t.Text(sk.Name);
        t.Int(4);
        t.Int(tracks.Count);
        t.Int(4); // bytes per number
        foreach (var bone in tracks)
            t.Int(bone);

        t.Object("hkaInterleavedUncompressedAnimation", 10, 2, 3, 4, 8);
        t.Int(1); // kind: interleaved
        t.Float(duration);
        t.Int(tracks.Count);
        t.Int(tracks.Count * swing.Rotations.Length);
        for (var f = 0; f < swing.Rotations.Length; f++)
        {
            foreach (var bone in tracks)
            {
                var p = swing.Positions[f][bone];
                var q = swing.Rotations[f][bone];
                t.Float(p.X);
                t.Float(p.Y);
                t.Float(p.Z);
                t.Float(0f);
                t.Float(q.X);
                t.Float(q.Y);
                t.Float(q.Z);
                t.Float(q.W);
                for (var s = 0; s < 4; s++)
                    t.Float(1f);
            }
        }

        t.Int(7); // end of file
        t.Byte(0xFF);
        return t.ToArray();
    }

    /// <summary>The binary tagfile encoding: variable-length numbers, and every text written once, then referred to by number.</summary>
    private sealed class TagWriter
    {
        private readonly MemoryStream stream = new();
        private readonly Dictionary<string, int> texts = new(StringComparer.Ordinal) { ["string"] = 0, [string.Empty] = 1 };
        private readonly List<string> typeNames = new();

        public TagWriter()
        {
            stream.Write(new byte[] { 0x1E, 0x0D, 0xB0, 0xCA, 0xCE, 0xFA, 0x11, 0xD0 });
        }

        public byte[] ToArray() => stream.ToArray();

        public void Byte(byte b) => stream.WriteByte(b);

        public void Float(float f)
        {
            Span<byte> b = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b, f);
            stream.Write(b);
        }

        public void Int(int value)
        {
            var negative = value < 0;
            var v = (uint)Math.Abs((long)value);
            var b = ((v & 0x3F) << 1) | (negative ? 1u : 0u);
            v >>= 6;
            while (v != 0)
            {
                stream.WriteByte((byte)(b | 0x80));
                b = v & 0x7F;
                v >>= 7;
            }

            stream.WriteByte((byte)b);
        }

        public void Text(string s)
        {
            if (texts.TryGetValue(s, out var known))
            {
                Int(-known);
                return;
            }

            var bytes = Encoding.Latin1.GetBytes(s);
            Int(bytes.Length);
            stream.Write(bytes);
            texts[s] = texts.Count;
        }

        /// <summary>Which of an object's members follow, as a bit field.</summary>
        public void Bits(int count, params int[] set)
        {
            var bytes = new byte[(count + 7) / 8];
            foreach (var i in set)
                bytes[i / 8] |= (byte)(1 << (i % 8));
            stream.Write(bytes);
        }

        public void Object(string type, int memberCount, params int[] members)
        {
            Int(4); // an object that others may refer to
            Int(typeNames.IndexOf(type) + 1);
            Bits(memberCount, members);
        }

        public void Type(string line)
        {
            var parts = line.Split('|');
            typeNames.Add(parts[0]);
            Int(2);
            Text(parts[0]);
            Int(int.Parse(parts[1]));
            Int(int.Parse(parts[2]));
            Int(parts.Length - 3);
            for (var i = 3; i < parts.Length; i++)
            {
                var member = parts[i].Split(':');
                Text(member[0]);
                Int(int.Parse(member[1]));
                if (member.Length > 2)
                    Text(member[2]);
            }
        }
    }
}
