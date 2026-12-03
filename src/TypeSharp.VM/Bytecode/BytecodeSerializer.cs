using System.Buffers.Binary;
using TypeSharp.IR;

namespace TypeSharp.VM.Bytecode;

public static class BytecodeSerializer
{
    private const uint Magic = 0x43425354; // TSBC
    private const int LegacyVersion = 2;
    private const int GeneratorVersion = 3;
    private const int ComputedRestVersion = 4;
    private const int NominalMathVersion = 5;
    private const int NumberOriginVersion = 6;
    private const int StringOriginVersion = 7;
    private const int Uint8LengthOriginVersion = 8;
    private const int Uint8SlotOriginVersion = 9;
    private const int StringBoxVersion = 10;
    private const int TemplateVersion = 11;
    private const int TaggedReferenceVersion = 12;
    private const int TypedDotTagVersion = 13;
    private const int OrdinaryIndexVersion = 14;
    private const int OwnDeleteVersion = 15;
    private const int OrdinaryInVersion = 16;
    private const int OrdinaryPlusVersion = 17;
    private const int DeclaredClassVersion = 18;
    private const int DynNumericVersion = 19;
    private const int ClassLineageVersion = 20;
    private const int NullishReceiverVersion = 21;
    private const int TdzVersion = 22;
    private const int IterVersion = 23;
    // Largest v8-length plus v9-slot tables, including bounded UTF-8 bytes.
    private const int MaxUint8ProofFrame = 96_000_000;
    private const int MaxCollectionLength = 1_000_000;

    public static void Serialize(Stream destination, BytecodeModule module)
    {
        ArgumentNullException.ThrowIfNull(destination);
        BytecodeVerifier.Verify(module);

        using var writer = new BinaryWriter(destination, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        var extensions = BytecodeVerifier.GetExtensions(module);
        bool writeLength = module.Uint8LengthOrigins != null;
        bool writeSlots = module.Uint8SlotOrigins != null;
        bool writeNumberSites = module.NumberCallSites.Count != 0;
        bool writeStringSites = module.StringCallSites.Count != 0;
        // The extension changes only verified Call operands, not the function
        // or proof layout. Keep that layout version explicit inside the envelope.
        bool taggedReference = BytecodeVerifier.HasTaggedReferenceExtension(module);
        // Width-identical instructions only; this envelope adds no section.
        // Outermost envelope (v22, RT-58): a Tdz:: Call operand (width-identical, no section). Older readers refuse it by version.
        // Outermost envelope (v23, RT-52): an IterOp instruction (lazy for...of), width-identical, no section.
        if (BytecodeVerifier.HasIterExtension(module)) writer.Write(IterVersion);
        if (BytecodeVerifier.HasTdzExtension(module)) writer.Write(TdzVersion);
        // Next envelope (v21): CheckReceiver instructions, width-identical to InstanceOfClass, no section.
        if (BytecodeVerifier.HasNullishReceiverExtension(module)) writer.Write(NullishReceiverVersion);
        // Next envelope: a class lineage section follows the declared-class rows.
        bool lineage = BytecodeVerifier.HasClassLineageExtension(module);
        if (lineage) writer.Write(ClassLineageVersion);
        if (BytecodeVerifier.HasDynNumericExtension(module)) writer.Write(DynNumericVersion);
        if (module.DeclaredClasses != null) writer.Write(DeclaredClassVersion);
        if (BytecodeVerifier.HasOrdinaryPlusExtension(module)) writer.Write(OrdinaryPlusVersion);
        if (BytecodeVerifier.HasOrdinaryInExtension(module)) writer.Write(OrdinaryInVersion);
        if (BytecodeVerifier.HasOwnDeleteExtension(module)) writer.Write(OwnDeleteVersion);
        if (BytecodeVerifier.HasOrdinaryIndexExtension(module)) writer.Write(OrdinaryIndexVersion);
        if (module.TypedDotTags != null) writer.Write(TypedDotTagVersion);
        if (taggedReference) writer.Write(TaggedReferenceVersion);
        else if (extensions.Template) writer.Write(TemplateVersion);
        if (extensions.StringBox) writer.Write(StringBoxVersion);
        writer.Write(writeSlots ? Uint8SlotOriginVersion : writeLength ? Uint8LengthOriginVersion : writeStringSites ? StringOriginVersion : writeNumberSites ? NumberOriginVersion : module.MathHookSites.Count != 0 ? NominalMathVersion :
            extensions.ComputedRest ? ComputedRestVersion : extensions.Generator ? GeneratorVersion : LegacyVersion);
        writer.Write(module.Name);
        writer.Write(module.Functions.Length);
        foreach (var function in module.Functions)
            WriteFunction(writer, function);
        if (writeSlots || writeLength || writeStringSites || writeNumberSites || module.MathHookSites.Count != 0)
        {
            writer.Write(module.MathHookSites.Count);
            foreach (var site in module.MathHookSites)
            {
                writer.Write(site.AllocationFunction);
                writer.Write(site.OpcodeOffset);
                writer.Write(site.ValueOfFunction);
                writer.Write(site.ToStringFunction);
                var owner = BytecodeVerifier.MathHookUtf8.GetBytes(site.Owner);
                writer.Write7BitEncodedInt(owner.Length);
                writer.Write(owner);
            }
        }
        if (writeSlots || writeLength || writeStringSites || writeNumberSites)
        {
            writer.Write(module.NumberCallSites.Count);
            foreach (var site in module.NumberCallSites)
            {
                writer.Write(site.FunctionOrdinal);
                writer.Write(site.OpcodeOffset);
                writer.Write((int)site.Kind);
            }
        }
        if (writeSlots || writeLength || writeStringSites)
        {
            writer.Write(module.StringCallSites.Count);
            foreach (var site in module.StringCallSites)
            {
                writer.Write(site.FunctionOrdinal);
                writer.Write(site.OpcodeOffset);
            }
        }
        if (module.Uint8SlotOrigins is { } slotOrigins)
        {
            writer.Write(Uint8ProofFrameSize(module.Uint8LengthOrigins, slotOrigins.Tables));
            writer.Write((byte)(writeLength ? 3 : 2));
            if (module.Uint8LengthOrigins is { } both)
                WriteUint8LengthSection(writer, both);
            WriteUint8SlotSection(writer, slotOrigins.Tables);
        }
        else if (module.Uint8LengthOrigins is { } length)
            WriteUint8LengthSection(writer, length);
        if (taggedReference) WriteTaggedReferenceSection(writer, module.TaggedReferences);
        if (module.TypedDotTags is { } dot) WriteTypedDotSection(writer, dot);
        if (module.DeclaredClasses is { } declared)
        {
            writer.Write(declared.Count);
            foreach (var row in declared)
            {
                writer.Write(row.Start);
                writer.Write(row.Count);
                writer.Write(row.CtorOrdinal);
                writer.Write(row.DisplayName);
            }
        }
        if (lineage)
        {
            var rows = module.ClassLineage?.Rows ?? [];
            writer.Write(rows.Count);
            foreach (var row in rows)
            {
                writer.Write(row.Name);
                writer.Write(row.Base);
            }
        }
    }

    public static BytecodeModule Deserialize(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var reader = new BinaryReader(source, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic)
            throw new BytecodeVerificationException("Invalid bytecode magic");
        int version = reader.ReadInt32();
        bool iter = version == IterVersion;
        if (iter) version = reader.ReadInt32();
        bool tdz = version == TdzVersion;
        if (tdz) version = reader.ReadInt32();
        bool nullishReceiver = version == NullishReceiverVersion;
        if (nullishReceiver) version = reader.ReadInt32();
        bool classLineage = version == ClassLineageVersion;
        if (classLineage) version = reader.ReadInt32();
        bool dynNumeric = version == DynNumericVersion;
        if (dynNumeric) version = reader.ReadInt32();
        bool declaredClasses = version == DeclaredClassVersion;
        if (declaredClasses) version = reader.ReadInt32();
        bool ordinaryPlus = version == OrdinaryPlusVersion;
        if (ordinaryPlus) version = reader.ReadInt32();
        bool ordinaryIn = version == OrdinaryInVersion;
        if (ordinaryIn) version = reader.ReadInt32();
        bool ownDelete = version == OwnDeleteVersion;
        if (ownDelete) version = reader.ReadInt32();
        bool ordinaryIndex = version == OrdinaryIndexVersion;
        if (ordinaryIndex) version = reader.ReadInt32();
        bool typedDot = version == TypedDotTagVersion;
        if (typedDot) version = reader.ReadInt32();
        bool taggedReference = version == TaggedReferenceVersion;
        bool template = taggedReference || version == TemplateVersion;
        if (template) version = reader.ReadInt32();
        bool stringBox = version == StringBoxVersion;
        if (stringBox) version = reader.ReadInt32();
        if (version is not (LegacyVersion or GeneratorVersion or ComputedRestVersion or NominalMathVersion or NumberOriginVersion or StringOriginVersion or Uint8LengthOriginVersion or Uint8SlotOriginVersion))
            throw new BytecodeVerificationException("Unsupported bytecode version");

        var name = reader.ReadString();
        int functionCount = ReadCount(reader, "function");
        var functions = new BytecodeFunction[functionCount];
        for (int i = 0; i < functions.Length; i++)
            functions[i] = ReadFunction(reader, template, taggedReference, typedDot);

        // Consume one frame without probing the next, including both sections for v6.
        MathHookSite[] sites = version >= NominalMathVersion ? ReadMathHookSites(reader, version >= NumberOriginVersion) : [];
        NumberCallSite[] numberSites = version >= NumberOriginVersion ? ReadNumberSites(reader, version >= StringOriginVersion) : [];
        StringCallSite[] stringSites = version >= StringOriginVersion ? ReadStringSites(reader, version >= Uint8LengthOriginVersion) : [];
        BytecodeModule module;
        if (version == Uint8SlotOriginVersion)
        {
            var proof = ReadUint8ProofFrame(reader);
            module = new BytecodeModule(name, functions, sites, numberSites, stringSites,
                proof.Length.Groups, proof.Length.Declarations, proof.Length.Sites, proof.Slots);
        }
        else if (version == Uint8LengthOriginVersion)
        {
            var length = ReadUint8LengthSection(reader);
            module = new BytecodeModule(name, functions, sites, numberSites, stringSites,
                length.Groups, length.Declarations, length.Sites);
        }
        else module = new BytecodeModule(name, functions, sites, numberSites, stringSites);
        if (taggedReference) module.TaggedReferences = ReadTaggedReferenceSection(reader);
        if (typedDot) module.TypedDotTags = ReadTypedDotSection(reader);
        if (declaredClasses) module.SetDeclaredClasses(ReadDeclaredClasses(reader));
        if (classLineage) module.ClassLineage = ReadClassLineage(reader);
        BytecodeVerifier.Verify(module);
        if (iter != BytecodeVerifier.HasIterExtension(module))
            throw new BytecodeVerificationException("Iteration instructions require bytecode version 23");
        if (tdz != BytecodeVerifier.HasTdzExtension(module))
            throw new BytecodeVerificationException("Tdz instructions require bytecode version 22");
        if (nullishReceiver != BytecodeVerifier.HasNullishReceiverExtension(module))
            throw new BytecodeVerificationException("Nullish receiver instructions require bytecode version 21");
        if (classLineage != BytecodeVerifier.HasClassLineageExtension(module))
            throw new BytecodeVerificationException("Class lineage instructions require bytecode version 20");
        if (dynNumeric != BytecodeVerifier.HasDynNumericExtension(module))
            throw new BytecodeVerificationException("Dynamic numeric instructions require bytecode version 19");
        if (ordinaryPlus != BytecodeVerifier.HasOrdinaryPlusExtension(module))
            throw new BytecodeVerificationException("Ordinary plus instructions require bytecode version 17");
        if (ordinaryIn != BytecodeVerifier.HasOrdinaryInExtension(module))
            throw new BytecodeVerificationException("Ordinary in instructions require bytecode version 16");
        if (ownDelete != BytecodeVerifier.HasOwnDeleteExtension(module))
            throw new BytecodeVerificationException("Ordinary own delete instructions require bytecode version 15");
        if (ordinaryIndex != BytecodeVerifier.HasOrdinaryIndexExtension(module))
            throw new BytecodeVerificationException("Ordinary index instructions require bytecode version 14");
        if (taggedReference != BytecodeVerifier.HasTaggedReferenceExtension(module))
            throw new BytecodeVerificationException("Tagged reference instructions require bytecode version 12");
        var extensions = BytecodeVerifier.GetExtensions(module);
        if (template != extensions.Template)
            throw new BytecodeVerificationException("Tagged template instructions require bytecode version 11");
        if (stringBox != extensions.StringBox)
            throw new BytecodeVerificationException("String box Call operands require bytecode version 10");
        if (version < ComputedRestVersion && extensions.ComputedRest)
            throw new BytecodeVerificationException("Computed object rest requires bytecode version 4");
        if (version < GeneratorVersion && extensions.Generator)
            throw new BytecodeVerificationException("Generator extension requires bytecode version 3");
        return module;
    }

    private static ClassLineage ReadClassLineage(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count is < 0 or > ClassLineage.MaxRows)
            throw new BytecodeVerificationException("Invalid class lineage row count");
        var rows = new ClassBaseRow[count];
        try
        {
            for (int i = 0; i < count; i++)
                rows[i] = new ClassBaseRow(reader.ReadString(), reader.ReadString());
        }
        catch (EndOfStreamException)
        {
            throw new BytecodeVerificationException("Truncated class lineage section");
        }
        return new ClassLineage(rows);
    }

    private static DeclaredClassRow[] ReadDeclaredClasses(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count is < 1 or > DeclaredClassRow.MaxRows)
            throw new BytecodeVerificationException("Invalid declared class row count");
        var rows = new DeclaredClassRow[count];
        for (int i = 0; i < count; i++)
        {
            int start = reader.ReadInt32();
            int length = reader.ReadInt32();
            int ctor = reader.ReadInt32();
            int bytes = reader.Read7BitEncodedInt();
            if (bytes is < 1 or > DeclaredClassRow.MaxDisplayBytes)
                throw new BytecodeVerificationException("Invalid declared class display length");
            var encoded = reader.ReadBytes(bytes);
            if (encoded.Length != bytes)
                throw new BytecodeVerificationException("Incomplete declared class display");
            try { rows[i] = new(start, length, BytecodeVerifier.MathHookUtf8.GetString(encoded), ctor); }
            catch (System.Text.DecoderFallbackException)
            {
                throw new BytecodeVerificationException("Invalid declared class display encoding");
            }
        }
        return rows;
    }

    private static void WriteTypedDotSection(BinaryWriter writer, TypedDotTagProofs proof)
    {
        writer.Write(proof.Groups.Count);
        writer.Write(proof.Sites.Count);
        writer.Write(proof.Loads.Count);
        foreach (var group in proof.Groups)
        {
            writer.Write(group.Start); writer.Write(group.Count); WriteText(group.LinkPrefix);
        }
        foreach (var site in proof.Sites)
        {
            WriteLocation(site.Resolve); writer.Write(site.InvokeOffset); writer.Write(site.Target);
            writer.Write((byte)(site.Getter ? 1 : 0)); WriteText(site.Key);
        }
        foreach (var load in proof.Loads) { WriteLocation(load.Site); writer.Write(load.Target); }

        void WriteLocation(TaggedLocation location) { writer.Write(location.Function); writer.Write(location.Offset); }
        void WriteText(string text)
        {
            var bytes = BytecodeVerifier.MathHookUtf8.GetBytes(text);
            writer.Write7BitEncodedInt(bytes.Length); writer.Write(bytes);
        }
    }

    private static TypedDotTagProofs ReadTypedDotSection(BinaryReader reader)
    {
        int groups = Count(), sites = Count(), loads = Count();
        if (groups == 0 || sites == 0) throw Invalid();
        var groupRows = new TaggedGroup[groups];
        var siteRows = new TypedDotSite[sites];
        var loadRows = new TaggedLoad[loads];
        for (int i = 0; i < groups; i++)
            groupRows[i] = new(reader.ReadInt32(), reader.ReadInt32(), Text());
        for (int i = 0; i < sites; i++)
        {
            var resolve = Location();
            int tail = reader.ReadInt32(), target = reader.ReadInt32();
            byte mode = reader.ReadByte();
            if (mode > 1) throw Invalid();
            siteRows[i] = new(resolve, tail, target, Text(), mode == 1);
        }
        for (int i = 0; i < loads; i++) loadRows[i] = new(Location(), reader.ReadInt32());
        return new(groupRows, siteRows, loadRows);

        static BytecodeVerificationException Invalid() => new("Invalid typed dot tag section");
        int Count()
        {
            int count = reader.ReadInt32();
            if ((uint)count > TypedDotTagProofs.MaxRows) throw Invalid();
            return count;
        }
        TaggedLocation Location() => new(reader.ReadInt32(), reader.ReadInt32());
        string Text()
        {
            int width = reader.Read7BitEncodedInt();
            if ((uint)width > TaggedReferenceProofs.MaxKeyBytes) throw Invalid();
            var bytes = reader.ReadBytes(width);
            if (bytes.Length != width) throw Invalid();
            try { return BytecodeVerifier.MathHookUtf8.GetString(bytes); }
            catch (System.Text.DecoderFallbackException) { throw Invalid(); }
        }
    }

    private static void WriteTaggedReferenceSection(BinaryWriter writer, TaggedReferenceProofs? proofs)
    {
        writer.Write(proofs?.Groups.Count ?? 0);
        writer.Write(proofs?.Selections.Count ?? 0);
        writer.Write(proofs?.Loads.Count ?? 0);
        if (proofs == null) return;
        foreach (var group in proofs.Groups)
        {
            writer.Write(group.Start);
            writer.Write(group.Count);
            WriteText(group.LinkPrefix, allowEmpty: true);
        }
        foreach (var row in proofs.Selections)
        {
            WriteLocation(row.Site);
            WriteLocation(row.Allocation);
            writer.Write(row.Members.Count);
            foreach (var member in row.Members)
            {
                WriteText(member.Key, allowEmpty: false);
                writer.Write(member.Function);
                writer.Write(member.Getter ? (byte)1 : (byte)0);
            }
        }
        foreach (var row in proofs.Loads)
        {
            WriteLocation(row.Site);
            writer.Write(row.Target);
        }
        void WriteLocation(TaggedLocation location) { writer.Write(location.Function); writer.Write(location.Offset); }
        void WriteText(string text, bool allowEmpty)
        {
            byte[] bytes = BytecodeVerifier.MathHookUtf8.GetBytes(text);
            if (bytes.Length < (allowEmpty ? 0 : 1) || bytes.Length > TaggedReferenceProofs.MaxKeyBytes)
                throw new BytecodeVerificationException("Invalid tagged member text width");
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
    }

    private static TaggedReferenceProofs? ReadTaggedReferenceSection(BinaryReader reader)
    {
        int groupCount = ReadCount();
        int selections = ReadCount();
        int loads = ReadCount();
        if (groupCount == 0 && selections == 0 && loads == 0) return null;
        if (groupCount == 0 || selections == 0 && loads == 0)
            throw new BytecodeVerificationException("Missing tagged origin group or site");
        var groups = new TaggedGroup[groupCount];
        for (int i = 0; i < groups.Length; i++)
            groups[i] = new(reader.ReadInt32(), reader.ReadInt32(), ReadText(allowEmpty: true));
        int totalMembers = 0;
        var selected = new TaggedSelection[selections];
        for (int i = 0; i < selected.Length; i++)
        {
            var site = ReadLocation();
            var allocation = ReadLocation();
            int size = ReadCount();
            if (size == 0 || size > TaggedReferenceProofs.MaxRows - totalMembers)
                throw new BytecodeVerificationException("Invalid tagged members total");
            totalMembers += size;
            var members = new TaggedMember[size];
            for (int j = 0; j < size; j++)
            {
                string key = ReadText(allowEmpty: false);
                int body = reader.ReadInt32();
                byte mode = reader.ReadByte();
                if (mode > 1) throw new BytecodeVerificationException("Invalid tagged member kind");
                members[j] = new(key, body, mode == 1);
            }
            selected[i] = new(site, allocation, members);
        }
        var loaded = new TaggedLoad[loads];
        for (int i = 0; i < loaded.Length; i++) loaded[i] = new(ReadLocation(), reader.ReadInt32());
        return new(groups, selected, loaded);

        string ReadText(bool allowEmpty)
        {
            int width = reader.ReadInt32();
            if (width < (allowEmpty ? 0 : 1) || width > TaggedReferenceProofs.MaxKeyBytes)
                throw new BytecodeVerificationException("Invalid tagged member text width");
            var bytes = reader.ReadBytes(width);
            if (bytes.Length != width) throw new BytecodeVerificationException("Truncated tagged member text");
            try { return BytecodeVerifier.MathHookUtf8.GetString(bytes); }
            catch (System.Text.DecoderFallbackException) { throw new BytecodeVerificationException("Invalid tagged member text encoding"); }
        }
        int ReadCount()
        {
            int count = reader.ReadInt32();
            if ((uint)count > TaggedReferenceProofs.MaxRows)
                throw new BytecodeVerificationException("Invalid tagged origins count");
            return count;
        }
        TaggedLocation ReadLocation() => new(reader.ReadInt32(), reader.ReadInt32());
    }

    private static int Uint8ProofFrameSize(Uint8LengthOrigins? length, Uint8SlotTables slots)
    {
        long size = 13L + 12L * slots.Groups.Count + 23L * slots.Declarations.Count + 12L * slots.Sites.Count;
        if (length != null)
            size += 12L + 12L * length.Groups.Count + 18L * length.Declarations.Count + 16L * length.Sites.Count;
        void Text(string text)
        {
            size += BytecodeVerifier.MathHookUtf8.GetByteCount(text);
            if (size > MaxUint8ProofFrame)
                throw new BytecodeVerificationException("Uint8Array proof frame too large");
        }
        foreach (var group in slots.Groups) Text(group.LinkPrefix);
        foreach (var row in slots.Declarations) Text(row.Owner);
        if (length != null)
        {
            foreach (var group in length.Groups) Text(group.LinkPrefix);
            foreach (var row in length.Declarations) Text(row.Owner);
        }
        return (int)size;
    }

    private static void WriteUint8SlotSection(BinaryWriter w, Uint8SlotTables tables)
    {
        void Text(string value)
        {
            var bytes = BytecodeVerifier.MathHookUtf8.GetBytes(value);
            w.Write(bytes.Length);
            w.Write(bytes);
        }
        w.Write(tables.Groups.Count);
        foreach (var group in tables.Groups)
        {
            w.Write(group.FunctionStart);
            w.Write(group.FunctionCount);
            Text(group.LinkPrefix);
        }
        w.Write(tables.Declarations.Count);
        foreach (var d in tables.Declarations)
        {
            w.Write(d.Group);
            Text(d.Owner);
            w.Write(d.Base);
            w.Write(d.Fields);
            w.Write(d.Barriers);
            w.Write(d.ValueOf);
            w.Write(d.Text);
            w.Write(d.Mangled);
        }
        w.Write(tables.Sites.Count);
        foreach (var site in tables.Sites)
        {
            w.Write(site.Function);
            w.Write(site.Offset);
            w.Write(site.Declaration);
        }
    }

    private static ((Uint8LengthGroup[]? Groups, Uint8LengthDeclaration[]? Declarations, Uint8LengthSite[]? Sites)
        Length, Uint8SlotTables Slots) ReadUint8ProofFrame(BinaryReader outer)
    {
        try
        {
            int size = outer.ReadInt32();
            if (size < 1 || size > MaxUint8ProofFrame)
                throw new BytecodeVerificationException("Invalid Uint8Array proof frame length");
            var bytes = outer.ReadBytes(size);
            if (bytes.Length != size) throw new EndOfStreamException();
            using var frame = new MemoryStream(bytes, writable: false);
            using var r = new BinaryReader(frame);
            byte flags = r.ReadByte();
            if (flags is not (2 or 3))
                throw new BytecodeVerificationException("Invalid Uint8Array proof frame flags");
            var length = flags == 3 ? ReadUint8LengthSection(r) : default;
            int Count(int minimumRowSize)
            {
                int count = r.ReadInt32();
                if (count < 1 || count > Uint8LengthOrigins.MaxRows ||
                    (long)count * minimumRowSize > frame.Length - frame.Position)
                    throw new BytecodeVerificationException("Invalid Uint8Array slot proof size");
                return count;
            }
            int textLeft = Uint8LengthOrigins.MaxTextBytes;
            string Text(int min)
            {
                int n = r.ReadInt32();
                if (n < min || n > textLeft || n > frame.Length - frame.Position)
                    throw new BytecodeVerificationException("Invalid Uint8Array slot proof text size");
                textLeft -= n;
                return BytecodeVerifier.MathHookUtf8.GetString(r.ReadBytes(n));
            }
            var groups = new Uint8LengthGroup[Count(12)];
            for (int i = 0; i < groups.Length; i++)
                groups[i] = new(r.ReadInt32(), r.ReadInt32(), Text(0));
            var declarations = new Uint8SlotDeclaration[Count(24)];
            for (int i = 0; i < declarations.Length; i++)
                declarations[i] = new(r.ReadInt32(), Text(1), r.ReadInt32(), r.ReadByte(), r.ReadByte(), r.ReadInt32(),
                    r.ReadInt32(), r.ReadByte());
            var sites = new Uint8SlotSite[Count(12)];
            for (int i = 0; i < sites.Length; i++)
                sites[i] = new(r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
            if (frame.Position != frame.Length)
                throw new BytecodeVerificationException("Trailing Uint8Array proof frame data");
            return (length, new Uint8SlotTables(groups, declarations, sites));
        }
        catch (EndOfStreamException)
        {
            throw new BytecodeVerificationException("Incomplete Uint8Array proof frame");
        }
        catch (System.Text.DecoderFallbackException)
        {
            throw new BytecodeVerificationException("Invalid Uint8Array slot proof UTF-8");
        }
    }

    private static void WriteUint8LengthSection(BinaryWriter writer, Uint8LengthOrigins proof)
    {
        void Text(string value)
        {
            byte[] bytes = BytecodeVerifier.MathHookUtf8.GetBytes(value);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        writer.Write(proof.Groups.Count);
        foreach (var group in proof.Groups)
        {
            writer.Write(group.FunctionStart);
            writer.Write(group.FunctionCount);
            Text(group.LinkPrefix);
        }
        writer.Write(proof.Declarations.Count);
        foreach (var row in proof.Declarations)
        {
            writer.Write(row.Group);
            Text(row.Owner);
            writer.Write(row.Base);
            writer.Write((byte)row.Descriptor);
            writer.Write(row.Getter);
            writer.Write((byte)(row.Mangled ? 1 : 0));
        }
        writer.Write(proof.Sites.Count);
        foreach (var row in proof.Sites)
        {
            writer.Write(row.Function);
            writer.Write(row.Offset);
            writer.Write(row.Declaration);
            writer.Write(row.Getter);
        }
    }

    internal static int ValidateUint8LengthProofCount(int count)
    {
        if (count < 1 || count > Uint8LengthOrigins.MaxRows)
            throw new BytecodeVerificationException("Invalid Uint8Array length proof size");
        return count;
    }

    private static (Uint8LengthGroup[] Groups, Uint8LengthDeclaration[] Declarations, Uint8LengthSite[] Sites)
        ReadUint8LengthSection(BinaryReader reader)
    {
        int Bounded(int min, int max)
        {
            int value = reader.ReadInt32();
            if (value < min || value > max)
                throw new BytecodeVerificationException("Invalid Uint8Array length proof size");
            return value;
        }
        string Text(int min)
        {
            int length = Bounded(min, Uint8LengthOrigins.MaxTextBytes);
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException();
            return BytecodeVerifier.MathHookUtf8.GetString(bytes);
        }

        try
        {
            var groups = new Uint8LengthGroup[ValidateUint8LengthProofCount(reader.ReadInt32())];
            for (int i = 0; i < groups.Length; i++)
                groups[i] = new Uint8LengthGroup(reader.ReadInt32(), reader.ReadInt32(), Text(0));
            var declarations = new Uint8LengthDeclaration[ValidateUint8LengthProofCount(reader.ReadInt32())];
            for (int i = 0; i < declarations.Length; i++)
            {
                int group = reader.ReadInt32();
                string owner = Text(1);
                int parent = reader.ReadInt32();
                byte descriptor = reader.ReadByte();
                int getter = reader.ReadInt32();
                byte mangled = reader.ReadByte();
                if (descriptor > (byte)Uint8LengthDescriptor.Getter || mangled > 1)
                    throw new BytecodeVerificationException("Invalid Uint8Array length proof descriptor");
                declarations[i] = new Uint8LengthDeclaration(group, owner, parent,
                    (Uint8LengthDescriptor)descriptor, getter, mangled == 1);
            }
            var sites = new Uint8LengthSite[ValidateUint8LengthProofCount(reader.ReadInt32())];
            for (int i = 0; i < sites.Length; i++)
                sites[i] = new Uint8LengthSite(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            return (groups, declarations, sites);
        }
        catch (EndOfStreamException)
        {
            throw new BytecodeVerificationException("Incomplete Uint8Array length proof");
        }
        catch (System.Text.DecoderFallbackException)
        {
            throw new BytecodeVerificationException("Invalid Uint8Array length proof UTF-8");
        }
    }

    private static MathHookSite[] ReadMathHookSites(BinaryReader reader, bool allowEmpty)
    {
        try
        {
            int count = reader.ReadInt32();
            if (count < (allowEmpty ? 0 : 1) || count > BytecodeVerifier.MaxMathHookEntries)
                throw new BytecodeVerificationException("Invalid Math hook site count");
            var sites = new MathHookSite[count];
            for (int i = 0; i < count; i++)
            {
                int allocation = reader.ReadInt32(), offset = reader.ReadInt32();
                int value = reader.ReadInt32(), text = reader.ReadInt32();
                int length = ReadMathHookOwnerLength(reader);
                var bytes = reader.ReadBytes(length);
                if (bytes.Length != length)
                    throw new BytecodeVerificationException("Incomplete Math hook owner");
                var owner = BytecodeVerifier.MathHookUtf8.GetString(bytes);
                sites[i] = new MathHookSite(allocation, offset, value, text, owner);
            }
            return sites;
        }
        catch (EndOfStreamException)
        {
            throw new BytecodeVerificationException("Incomplete Math hook table");
        }
        catch (System.Text.DecoderFallbackException)
        {
            throw new BytecodeVerificationException("Invalid Math hook owner UTF-8");
        }
    }

    private static NumberCallSite[] ReadNumberSites(BinaryReader reader, bool allowEmpty)
    {
        try
        {
            int count = reader.ReadInt32();
            if (count < (allowEmpty ? 0 : 1) || count > BytecodeVerifier.MaxNumberSiteEntries)
                throw new BytecodeVerificationException("Invalid Number site count");
            var sites = new NumberCallSite[count];
            for (int i = 0; i < count; i++)
                sites[i] = new NumberCallSite(reader.ReadInt32(), reader.ReadInt32(), (NumberSiteKind)reader.ReadInt32());
            return sites;
        }
        catch (EndOfStreamException)
        {
            throw new BytecodeVerificationException("Incomplete Number site table");
        }
    }

    private static StringCallSite[] ReadStringSites(BinaryReader reader, bool allowEmpty)
    {
        try
        {
            int count = reader.ReadInt32();
            if (count < (allowEmpty ? 0 : 1) || count > BytecodeVerifier.MaxStringSiteEntries)
                throw new BytecodeVerificationException("Invalid String site count");
            var sites = new StringCallSite[count];
            for (int i = 0; i < sites.Length; i++)
                sites[i] = new StringCallSite(reader.ReadInt32(), reader.ReadInt32());
            return sites;
        }
        catch (EndOfStreamException)
        {
            throw new BytecodeVerificationException("Incomplete String site table");
        }
    }

    private static int ReadMathHookOwnerLength(BinaryReader reader)
    {
        int length = 0;
        // The maximum authorized byte length fits in at most three groups.
        for (int shift = 0; shift <= 14; shift += 7)
        {
            int digit = reader.ReadByte();
            length |= (digit & 0x7F) << shift;
            if ((digit & 0x80) != 0) continue;
            if ((shift != 0 && digit == 0) || length is < 1 or > BytecodeVerifier.MaxMathHookOwnerBytes)
                throw new BytecodeVerificationException("Noncanonical Math hook owner length");
            return length;
        }
        throw new BytecodeVerificationException("Invalid Math hook owner length");
    }

    private static void WriteFunction(BinaryWriter writer, BytecodeFunction function)
    {
        writer.Write(function.Name);
        writer.Write(function.ParameterCount);
        writer.Write(function.LocalCount);
        writer.Write(function.IsAsync);
        writer.Write(function.IsGenerator);
        writer.Write(function.RestParameterIndex);
        WriteArray(writer, function.Instructions, writer.Write);
        WriteArray(writer, function.StringConstants, writer.Write);
        WriteArray(writer, function.IntegerConstants, writer.Write);
        WriteArray(writer, function.DoubleConstants, writer.Write);
        writer.Write(function.DecimalConstants.Length);
        foreach (var value in function.DecimalConstants)
        {
            foreach (var part in decimal.GetBits(value))
                writer.Write(part);
        }
    }

    private static BytecodeFunction ReadFunction(BinaryReader reader, bool template, bool taggedReference, bool typedDot)
    {
        var name = reader.ReadString();
        int parameterCount = reader.ReadInt32();
        int localCount = reader.ReadInt32();
        bool isAsync = reader.ReadBoolean();
        bool isGenerator = reader.ReadBoolean();
        int restParameterIndex = reader.ReadInt32();
        var instructions = ReadArray(reader, "instruction", reader.ReadByte);
        var strings = ReadFunctionStrings(reader, instructions, template, taggedReference, typedDot);
        var integers = ReadArray(reader, "integer", reader.ReadInt64);
        var doubles = ReadArray(reader, "double", reader.ReadDouble);
        int decimalCount = ReadCount(reader, "decimal");
        var decimals = new decimal[decimalCount];
        for (int i = 0; i < decimals.Length; i++)
            decimals[i] = new decimal(new[] { reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32() });

        return new BytecodeFunction(name, instructions, parameterCount, localCount, isAsync,
            strings, integers, doubles, decimals, operandStackCapacity: 0, isGenerator, restParameterIndex);
    }

    private static string[] ReadFunctionStrings(BinaryReader reader, byte[] instructions, bool template, bool taggedReference, bool typedDot)
    {
        int count = ReadCount(reader, "string");
        HashSet<int>? descriptors = null;
        for (int at = 0; at < instructions.Length;)
        {
            byte opcode = instructions[at];
            if (!OpcodeFormats.TryGet(opcode, out var format) || format.OperandBytes > instructions.Length - at - 1)
            {
                if (!template) break; // retain legacy verifier diagnostics and layout
                throw new BytecodeVerificationException("Invalid stream instruction boundary");
            }
            if (!typedDot && BytecodeVerifier.IsTypedDotOpcode(opcode))
                throw new BytecodeVerificationException("Typed dot instructions require bytecode version 13");
            if (!taggedReference && BytecodeVerifier.IsTaggedReferenceOpcode(opcode))
                throw new BytecodeVerificationException("Tagged reference instructions require bytecode version 12");
            if (opcode is >= Opcodes.LoadTemplateObject and <= Opcodes.CallTemplateMethod && !template)
                throw new BytecodeVerificationException("Template instructions require bytecode version 11");
            if (opcode is Opcodes.LoadTemplateObject or Opcodes.LoadTemplateText)
            {
                int index = BinaryPrimitives.ReadInt32LittleEndian(instructions.AsSpan(at + 1, 4));
                if ((uint)index >= (uint)count) throw new BytecodeVerificationException("Invalid template descriptor index");
                (descriptors ??= new()).Add(index);
            }
            at += format.OperandBytes + 1;
        }

        var strings = new string[count];
        for (int i = 0; i < count; i++)
        {
            if (descriptors?.Contains(i) != true)
            {
                strings[i] = reader.ReadString();
                continue;
            }
            int length = reader.Read7BitEncodedInt();
            if (length is < 17 or > TemplateDescriptor.MaxEncodedLength)
                throw new BytecodeVerificationException("Invalid encoded template descriptor length");
            // BinaryWriter's string prefix counts bytes. This descriptor's
            // verified alphabet is ASCII, so enforce the cap before allocating
            // the string and consume exactly this frame without a UTF-8 copy.
            strings[i] = string.Create(length, reader, static (span, stream) =>
            {
                for (int at = 0; at < span.Length; at++)
                {
                    byte c = stream.ReadByte();
                    if (c is not (>= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f'))
                        throw new BytecodeVerificationException("Invalid template descriptor ASCII");
                    span[at] = (char)c;
                }
            });
        }
        return strings;
    }

    private static void WriteArray<T>(BinaryWriter writer, T[] values, Action<T> write)
    {
        writer.Write(values.Length);
        foreach (var value in values)
            write(value);
    }

    private static T[] ReadArray<T>(BinaryReader reader, string name, Func<T> read)
    {
        int count = ReadCount(reader, name);
        var values = new T[count];
        for (int i = 0; i < count; i++)
            values[i] = read();
        return values;
    }

    private static int ReadCount(BinaryReader reader, string name)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > MaxCollectionLength)
            throw new BytecodeVerificationException($"Invalid {name} count {count}");
        return count;
    }
}
