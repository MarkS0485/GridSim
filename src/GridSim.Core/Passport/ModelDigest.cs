using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GridSim.Core.Assets;
using GridSim.Core.Assets.Protection;
using GridSim.Core.Model;
using GridSim.Core.Protection;

namespace GridSim.Core.Passport;

/// <summary>
/// The model digest, scheme <c>gridsim-model-digest/1</c> (design: docs/technical/design/model-passport.md): the identity of
/// everything a <see cref="GridModel"/> holds, as one lower-case hex SHA-256, for the model passport.
///
/// <para>It differs from <see cref="ModelFingerprint"/> on purpose, and does not replace it. The fingerprint is defined by
/// each record's <c>ToString()</c> and leaves out the name, boundaries, asset dynamics and protection; it refuses pairing a
/// result with a different model inside one build. A passport must verify on a later build, so this digest is an explicit,
/// frozen list of fields, written in a fixed binary form with no text formatting at all:</para>
/// <list type="bullet">
/// <item>every <see cref="double"/> is its 64 IEEE 754 bits (<see cref="BitConverter.DoubleToInt64Bits"/>), little-endian,
/// so -0.0 and +0.0 and every NaN payload stay distinct and nothing is rounded;</item>
/// <item>integers are fixed-width little-endian, booleans one byte, enums their member name (an undefined value
/// <c>#&lt;number&gt;</c>), strings a length-prefixed strict UTF-8 (an unpaired surrogate is refused);</item>
/// <item>a null is the byte 0, a present value the byte 1 then the value; a list its count then its items in order; a map
/// its count then its entries sorted by the ordinal order of their keys, so insertion order never matters;</item>
/// <item>each record opens with its shape name and each field with its name, so no two shapes can encode alike.</item>
/// </list>
///
/// <para>Every public property of every shape is either written (its field list) or named as derived (computed from the
/// written ones). <c>ModelDigestSchemaTests</c> reflects over the model types and fails when a property is neither, so a
/// field added to a record cannot be missed silently: it forces a deliberate new scheme (<c>/2</c>), and old passports keep
/// verifying against <c>/1</c>. No reflection is used here (Core is AOT-compiled).</para>
/// </summary>
public static class ModelDigest
{
    /// <summary>The scheme this class computes.</summary>
    public const string Scheme = "gridsim-model-digest/1";

    /// <summary>The digest of <paramref name="model"/>: 64 lower-case hexadecimal characters.</summary>
    public static string Of(GridModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var w = new DigestWriter();
        w.Str(Scheme);
        GridModelShape.Write(w, model);
        return Convert.ToHexStringLower(SHA256.HashData(w.ToArray()));
    }

    /// <summary>The digest's exact input bytes (the scheme then the model). For tests and for an outside re-implementation.</summary>
    public static byte[] Encode(GridModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var w = new DigestWriter();
        w.Str(Scheme);
        GridModelShape.Write(w, model);
        return w.ToArray();
    }

    /// <summary>One shape: the type it encodes, the fields it writes (in order) and the public properties it leaves out
    /// because they are computed from the written ones.</summary>
    internal sealed record ShapeInfo(Type Type, string Name, IReadOnlyList<string> Fields, IReadOnlyList<string> Derived);

    /// <summary>Every shape of the scheme, for the drift guard.</summary>
    internal static IReadOnlyList<ShapeInfo> Shapes { get; } =
    [
        GridModelShape.Info,
        BusShape.Info, ZipShape.Info, GeneratorShape.Info, MachineZeroSequenceShape.Info, CostShape.Info, BranchShape.Info, OltcShape.Info,
        TapCorrectionShape.Info, CorrectionPointShape.Info, BoundaryShape.Info, BoundaryBranchShape.Info,
        LccLinkShape.Info, LccConverterShape.Info, VscLinkShape.Info, VscConverterShape.Info, MtdcLinkShape.Info,
        MtdcConverterShape.Info, MtdcDcBusShape.Info, MtdcDcLineShape.Info, FactsShape.Info, SvcShape.Info,
        InductionShape.Info, FlowControlShape.Info, MutualShape.Info,
        AssetDynamicsShape.Info, AssetLibraryShape.Info, AssetClassShape.Info, AssetProvenanceShape.Info,
        AssetBindingSetShape.Info, AssetBindingShape.Info, ProtectionModelShape.Info, ProtectionInstanceShape.Info,
        UnitProtectionSetShape.Info, UnitProtectionClassShape.Info, UnitProtectionAssignmentShape.Info,
        UnitProtectionLayerShape.Info,
    ];

    // ---- the shapes. Each Info lists exactly the fields Write writes, in the same order. ----

    private static class GridModelShape
    {
        public static readonly ShapeInfo Info = new(typeof(GridModel), "model",
            ["Name", "FrequencyHz", "BaseMva", "DroppedGeneratorRows", "Buses", "AllGenerators", "Branches", "Oltcs",
             "Boundaries", "LccLinks", "VscLinks", "MtdcLinks", "FactsDevices", "StaticVarCompensators",
             "InductionMachines", "TransformerFlowControls", "ZeroSequenceMutuals", "AssetDynamics", "Protections",
             "UnitProtection"],
            // Generators and OutOfServiceGenerators are the in-service and out-of-service parts of AllGenerators; the rest
            // are computed from the written fields.
            ["Generators", "OutOfServiceGenerators", "BusCount", "HasCoupledDevices", "SystemInertiaGvaS",
             "SystemInertiaMwS"]);

        public static void Write(DigestWriter w, GridModel m)
        {
            w.Begin(Info.Name);
            w.Field("Name"); w.Str(m.Name);
            w.Field("FrequencyHz"); w.F64(m.FrequencyHz);
            w.Field("BaseMva"); w.F64(m.BaseMva);
            w.Field("DroppedGeneratorRows"); w.I32(m.DroppedGeneratorRows);
            w.Field("Buses"); w.List(m.Buses, BusShape.Write);
            w.Field("AllGenerators"); w.List(m.AllGenerators, GeneratorShape.Write);
            w.Field("Branches"); w.List(m.Branches, BranchShape.Write);
            w.Field("Oltcs"); w.List(m.Oltcs, OltcShape.Write);
            w.Field("Boundaries"); w.List(m.Boundaries, BoundaryShape.Write);
            w.Field("LccLinks"); w.List(m.LccLinks, LccLinkShape.Write);
            w.Field("VscLinks"); w.List(m.VscLinks, VscLinkShape.Write);
            w.Field("MtdcLinks"); w.List(m.MtdcLinks, MtdcLinkShape.Write);
            w.Field("FactsDevices"); w.List(m.FactsDevices, FactsShape.Write);
            w.Field("StaticVarCompensators"); w.List(m.StaticVarCompensators, SvcShape.Write);
            w.Field("InductionMachines"); w.List(m.InductionMachines, InductionShape.Write);
            w.Field("TransformerFlowControls"); w.List(m.TransformerFlowControls, FlowControlShape.Write);
            w.Field("ZeroSequenceMutuals"); w.List(m.ZeroSequenceMutuals, MutualShape.Write);
            w.Field("AssetDynamics"); w.Opt(m.AssetDynamics, AssetDynamicsShape.Write);
            w.Field("Protections"); w.Opt(m.Protections, ProtectionModelShape.Write);
            w.Field("UnitProtection"); w.Opt(m.UnitProtection, UnitProtectionSetShape.Write);
        }
    }

    private static class BusShape
    {
        public static readonly ShapeInfo Info = new(typeof(Bus), "bus",
            ["Id", "Type", "Pd", "Qd", "Gs", "Bs", "BaseKv", "Vm", "VaDeg", "Name", "X", "Y", "Zip", "VminPu", "VmaxPu"], []);

        public static void Write(DigestWriter w, Bus b)
        {
            w.Begin(Info.Name);
            w.Field("Id"); w.I32(b.Id);
            w.Field("Type"); w.Enum(b.Type);
            w.Field("Pd"); w.F64(b.Pd);
            w.Field("Qd"); w.F64(b.Qd);
            w.Field("Gs"); w.F64(b.Gs);
            w.Field("Bs"); w.F64(b.Bs);
            w.Field("BaseKv"); w.F64(b.BaseKv);
            w.Field("Vm"); w.F64(b.Vm);
            w.Field("VaDeg"); w.F64(b.VaDeg);
            w.Field("Name"); w.Str(b.Name);
            w.Field("X"); w.F64(b.X);
            w.Field("Y"); w.F64(b.Y);
            w.Field("Zip"); w.Opt(b.Zip, ZipShape.Write);
            w.Field("VminPu"); w.F64(b.VminPu);
            w.Field("VmaxPu"); w.F64(b.VmaxPu);
        }
    }

    private static class ZipShape
    {
        public static readonly ShapeInfo Info = new(typeof(ZipLoad), "zip", ["Ap", "Bp", "Cp", "Aq", "Bq", "Cq"], ["VariesWithVoltage"]);

        public static void Write(DigestWriter w, ZipLoad z)
        {
            w.Begin(Info.Name);
            w.Field("Ap"); w.F64(z.Ap);
            w.Field("Bp"); w.F64(z.Bp);
            w.Field("Cp"); w.F64(z.Cp);
            w.Field("Aq"); w.F64(z.Aq);
            w.Field("Bq"); w.F64(z.Bq);
            w.Field("Cq"); w.F64(z.Cq);
        }
    }

    private static class GeneratorShape
    {
        public static readonly ShapeInfo Info = new(typeof(Generator), "generator",
            ["Bus", "Pg", "Qg", "Vg", "Qmin", "Qmax", "Pmin", "Pmax", "MBase", "H", "Name", "Type", "DynamicsClass",
             "SubtransientXdPu", "NegativeSeqXPu", "ConverterInterfaced", "ConverterFaultCurrentPu", "PowerFlowOnly",
             "UnitTransformerXPu", "GridForming", "InService", "Cost", "ReactiveCost", "ZeroSequenceZPu"],
            ["IsConverterInterfaced", "EffectiveConverterFaultCurrentPu"]);

        public static void Write(DigestWriter w, Generator g)
        {
            w.Begin(Info.Name);
            w.Field("Bus"); w.I32(g.Bus);
            w.Field("Pg"); w.F64(g.Pg);
            w.Field("Qg"); w.F64(g.Qg);
            w.Field("Vg"); w.F64(g.Vg);
            w.Field("Qmin"); w.F64(g.Qmin);
            w.Field("Qmax"); w.F64(g.Qmax);
            w.Field("Pmin"); w.F64(g.Pmin);
            w.Field("Pmax"); w.F64(g.Pmax);
            w.Field("MBase"); w.F64(g.MBase);
            w.Field("H"); w.F64(g.H);
            w.Field("Name"); w.Str(g.Name);
            w.Field("Type"); w.Str(g.Type);
            w.Field("DynamicsClass"); w.Str(g.DynamicsClass);
            w.Field("SubtransientXdPu"); w.F64(g.SubtransientXdPu);
            w.Field("NegativeSeqXPu"); w.F64(g.NegativeSeqXPu);
            w.Field("ConverterInterfaced"); w.Bool(g.ConverterInterfaced);
            w.Field("ConverterFaultCurrentPu"); w.F64(g.ConverterFaultCurrentPu);
            w.Field("PowerFlowOnly"); w.Bool(g.PowerFlowOnly);
            w.Field("UnitTransformerXPu"); w.F64(g.UnitTransformerXPu);
            w.Field("GridForming"); w.Bool(g.GridForming);
            w.Field("InService"); w.Bool(g.InService);
            w.Field("Cost"); w.Opt(g.Cost, CostShape.Write);
            w.Field("ReactiveCost"); w.Opt(g.ReactiveCost, CostShape.Write);
            w.Field("ZeroSequenceZPu"); w.OptValue(g.ZeroSequenceZPu, MachineZeroSequenceShape.Write);
        }
    }

    private static class MachineZeroSequenceShape
    {
        public static readonly ShapeInfo Info = new(typeof(MachineZeroSequence), "machine-zero-sequence", ["RPu", "XPu"], []);

        public static void Write(DigestWriter w, MachineZeroSequence z)
        {
            w.Begin(Info.Name);
            w.Field("RPu"); w.F64(z.RPu);
            w.Field("XPu"); w.F64(z.XPu);
        }
    }

    private static class CostShape
    {
        public static readonly ShapeInfo Info = new(typeof(GeneratorCost), "cost",
            ["Model", "StartupCost", "ShutdownCost", "Coefficients"], ["PointCount"]);

        public static void Write(DigestWriter w, GeneratorCost c)
        {
            w.Begin(Info.Name);
            w.Field("Model"); w.Enum(c.Model);
            w.Field("StartupCost"); w.F64(c.StartupCost);
            w.Field("ShutdownCost"); w.F64(c.ShutdownCost);
            w.Field("Coefficients"); w.List(c.Coefficients, static (x, v) => x.F64(v));
        }
    }

    private static class BranchShape
    {
        public static readonly ShapeInfo Info = new(typeof(Branch), "branch",
            ["From", "To", "R", "X", "B", "TapRatio", "PhaseShiftDeg", "RateAMva", "Name", "IsTransformer", "DynamicsClass",
             "InService", "LengthKm", "Equipment", "R0", "X0", "FromWinding", "ToWinding", "FromNeutralXPu", "ToNeutralXPu",
             "RateBMva", "RateCMva"], []);

        public static void Write(DigestWriter w, Branch b)
        {
            w.Begin(Info.Name);
            w.Field("From"); w.I32(b.From);
            w.Field("To"); w.I32(b.To);
            w.Field("R"); w.F64(b.R);
            w.Field("X"); w.F64(b.X);
            w.Field("B"); w.F64(b.B);
            w.Field("TapRatio"); w.F64(b.TapRatio);
            w.Field("PhaseShiftDeg"); w.F64(b.PhaseShiftDeg);
            w.Field("RateAMva"); w.F64(b.RateAMva);
            w.Field("Name"); w.Str(b.Name);
            w.Field("IsTransformer"); w.Bool(b.IsTransformer);
            w.Field("DynamicsClass"); w.Str(b.DynamicsClass);
            w.Field("InService"); w.Bool(b.InService);
            w.Field("LengthKm"); w.F64(b.LengthKm);
            w.Field("Equipment"); w.Str(b.Equipment);
            w.Field("R0"); w.F64(b.R0);
            w.Field("X0"); w.F64(b.X0);
            w.Field("FromWinding"); w.Enum(b.FromWinding);
            w.Field("ToWinding"); w.Enum(b.ToWinding);
            w.Field("FromNeutralXPu"); w.F64(b.FromNeutralXPu);
            w.Field("ToNeutralXPu"); w.F64(b.ToNeutralXPu);
            w.Field("RateBMva"); w.F64(b.RateBMva);
            w.Field("RateCMva"); w.F64(b.RateCMva);
        }
    }

    private static class OltcShape
    {
        public static readonly ShapeInfo Info = new(typeof(Oltc), "oltc",
            ["Transformer", "ControlsBus", "TargetVpu", "MinTap", "MaxTap", "StepPu", "DeadbandPu", "ImpedanceCorrection"], []);

        public static void Write(DigestWriter w, Oltc o)
        {
            w.Begin(Info.Name);
            w.Field("Transformer"); w.Str(o.Transformer);
            w.Field("ControlsBus"); w.I32(o.ControlsBus);
            w.Field("TargetVpu"); w.F64(o.TargetVpu);
            w.Field("MinTap"); w.F64(o.MinTap);
            w.Field("MaxTap"); w.F64(o.MaxTap);
            w.Field("StepPu"); w.F64(o.StepPu);
            w.Field("DeadbandPu"); w.F64(o.DeadbandPu);
            w.Field("ImpedanceCorrection"); w.Opt(o.ImpedanceCorrection, TapCorrectionShape.Write);
        }
    }

    private static class TapCorrectionShape
    {
        public static readonly ShapeInfo Info = new(typeof(TapImpedanceCorrection), "tap-correction",
            ["BaseR", "BaseX", "RatioScale", "Points"], []);

        public static void Write(DigestWriter w, TapImpedanceCorrection t)
        {
            w.Begin(Info.Name);
            w.Field("BaseR"); w.F64(t.BaseR);
            w.Field("BaseX"); w.F64(t.BaseX);
            w.Field("RatioScale"); w.F64(t.RatioScale);
            w.Field("Points"); w.List(t.Points, CorrectionPointShape.Write);
        }
    }

    private static class CorrectionPointShape
    {
        public static readonly ShapeInfo Info = new(typeof(ImpedanceCorrectionPoint), "correction-point", ["T", "ReF", "ImF"], []);

        public static void Write(DigestWriter w, ImpedanceCorrectionPoint p)
        {
            w.Begin(Info.Name);
            w.Field("T"); w.F64(p.T);
            w.Field("ReF"); w.F64(p.ReF);
            w.Field("ImF"); w.F64(p.ImF);
        }
    }

    private static class BoundaryShape
    {
        public static readonly ShapeInfo Info = new(typeof(Boundary), "boundary", ["Name", "LimitMw", "Branches"], []);

        public static void Write(DigestWriter w, Boundary b)
        {
            w.Begin(Info.Name);
            w.Field("Name"); w.Str(b.Name);
            w.Field("LimitMw"); w.F64(b.LimitMw);
            w.Field("Branches"); w.List(b.Branches, BoundaryBranchShape.Write);
        }
    }

    private static class BoundaryBranchShape
    {
        public static readonly ShapeInfo Info = new(typeof(BoundaryBranch), "boundary-branch", ["Branch", "Direction"], []);

        public static void Write(DigestWriter w, BoundaryBranch b)
        {
            w.Begin(Info.Name);
            w.Field("Branch"); w.Str(b.Branch);
            w.Field("Direction"); w.I32(b.Direction);
        }
    }

    private static class LccConverterShape
    {
        public static readonly ShapeInfo Info = new(typeof(LccConverter), "lcc-converter",
            ["Bus", "Bridges", "AngleMaxDeg", "AngleMinDeg", "RcOhms", "XcOhms", "BaseKv", "TransformerRatio", "Tap", "TapMax",
             "TapMin", "TapStep"], []);

        public static void Write(DigestWriter w, LccConverter c)
        {
            w.Begin(Info.Name);
            w.Field("Bus"); w.I32(c.Bus);
            w.Field("Bridges"); w.I32(c.Bridges);
            w.Field("AngleMaxDeg"); w.F64(c.AngleMaxDeg);
            w.Field("AngleMinDeg"); w.F64(c.AngleMinDeg);
            w.Field("RcOhms"); w.F64(c.RcOhms);
            w.Field("XcOhms"); w.F64(c.XcOhms);
            w.Field("BaseKv"); w.F64(c.BaseKv);
            w.Field("TransformerRatio"); w.F64(c.TransformerRatio);
            w.Field("Tap"); w.F64(c.Tap);
            w.Field("TapMax"); w.F64(c.TapMax);
            w.Field("TapMin"); w.F64(c.TapMin);
            w.Field("TapStep"); w.F64(c.TapStep);
        }
    }

    private static class LccLinkShape
    {
        public static readonly ShapeInfo Info = new(typeof(LccDcLink), "lcc-link",
            ["Name", "Mode", "ResistanceOhms", "Setpoint", "ScheduledDcKv", "ModeSwitchDcKv", "CompoundingOhms", "MarginPu",
             "Rectifier", "Inverter"], []);

        public static void Write(DigestWriter w, LccDcLink l)
        {
            w.Begin(Info.Name);
            w.Field("Name"); w.Str(l.Name);
            w.Field("Mode"); w.Enum(l.Mode);
            w.Field("ResistanceOhms"); w.F64(l.ResistanceOhms);
            w.Field("Setpoint"); w.F64(l.Setpoint);
            w.Field("ScheduledDcKv"); w.F64(l.ScheduledDcKv);
            w.Field("ModeSwitchDcKv"); w.F64(l.ModeSwitchDcKv);
            w.Field("CompoundingOhms"); w.F64(l.CompoundingOhms);
            w.Field("MarginPu"); w.F64(l.MarginPu);
            w.Field("Rectifier"); w.Opt(l.Rectifier, LccConverterShape.Write);
            w.Field("Inverter"); w.Opt(l.Inverter, LccConverterShape.Write);
        }
    }

    private static class VscConverterShape
    {
        public static readonly ShapeInfo Info = new(typeof(VscConverter), "vsc-converter",
            ["Bus", "DcControl", "AcControl", "DcSetpoint", "AcSetpoint", "LossAKw", "LossBKwPerA", "MinLossKw", "SmaxMva",
             "ImaxA", "PowerWeight", "QmaxMvar", "QminMvar"], []);

        public static void Write(DigestWriter w, VscConverter c)
        {
            w.Begin(Info.Name);
            w.Field("Bus"); w.I32(c.Bus);
            w.Field("DcControl"); w.Enum(c.DcControl);
            w.Field("AcControl"); w.Enum(c.AcControl);
            w.Field("DcSetpoint"); w.F64(c.DcSetpoint);
            w.Field("AcSetpoint"); w.F64(c.AcSetpoint);
            w.Field("LossAKw"); w.F64(c.LossAKw);
            w.Field("LossBKwPerA"); w.F64(c.LossBKwPerA);
            w.Field("MinLossKw"); w.F64(c.MinLossKw);
            w.Field("SmaxMva"); w.F64(c.SmaxMva);
            w.Field("ImaxA"); w.F64(c.ImaxA);
            w.Field("PowerWeight"); w.F64(c.PowerWeight);
            w.Field("QmaxMvar"); w.F64(c.QmaxMvar);
            w.Field("QminMvar"); w.F64(c.QminMvar);
        }
    }

    private static class VscLinkShape
    {
        public static readonly ShapeInfo Info = new(typeof(VscDcLink), "vsc-link", ["Name", "ResistanceOhms", "First", "Second"], []);

        public static void Write(DigestWriter w, VscDcLink l)
        {
            w.Begin(Info.Name);
            w.Field("Name"); w.Str(l.Name);
            w.Field("ResistanceOhms"); w.F64(l.ResistanceOhms);
            w.Field("First"); w.Opt(l.First, VscConverterShape.Write);
            w.Field("Second"); w.Opt(l.Second, VscConverterShape.Write);
        }
    }

    private static class MtdcConverterShape
    {
        public static readonly ShapeInfo Info = new(typeof(MtdcConverter), "mtdc-converter",
            ["Bus", "Bridges", "AngleMaxDeg", "AngleMinDeg", "RcOhms", "XcOhms", "BaseKv", "TransformerRatio", "Tap", "TapMax",
             "TapMin", "TapStep", "Setpoint", "DcBus"], []);

        public static void Write(DigestWriter w, MtdcConverter c)
        {
            w.Begin(Info.Name);
            w.Field("Bus"); w.I32(c.Bus);
            w.Field("Bridges"); w.I32(c.Bridges);
            w.Field("AngleMaxDeg"); w.F64(c.AngleMaxDeg);
            w.Field("AngleMinDeg"); w.F64(c.AngleMinDeg);
            w.Field("RcOhms"); w.F64(c.RcOhms);
            w.Field("XcOhms"); w.F64(c.XcOhms);
            w.Field("BaseKv"); w.F64(c.BaseKv);
            w.Field("TransformerRatio"); w.F64(c.TransformerRatio);
            w.Field("Tap"); w.F64(c.Tap);
            w.Field("TapMax"); w.F64(c.TapMax);
            w.Field("TapMin"); w.F64(c.TapMin);
            w.Field("TapStep"); w.F64(c.TapStep);
            w.Field("Setpoint"); w.F64(c.Setpoint);
            w.Field("DcBus"); w.I32(c.DcBus);
        }
    }

    private static class MtdcDcBusShape
    {
        public static readonly ShapeInfo Info = new(typeof(MtdcDcBus), "mtdc-dc-bus", ["Number", "AcBus", "GroundOhms", "Name"], []);

        public static void Write(DigestWriter w, MtdcDcBus b)
        {
            w.Begin(Info.Name);
            w.Field("Number"); w.I32(b.Number);
            w.Field("AcBus"); w.I32(b.AcBus);
            w.Field("GroundOhms"); w.F64(b.GroundOhms);
            w.Field("Name"); w.Str(b.Name);
        }
    }

    private static class MtdcDcLineShape
    {
        public static readonly ShapeInfo Info = new(typeof(MtdcDcLine), "mtdc-dc-line", ["FromDcBus", "ToDcBus", "ResistanceOhms"], []);

        public static void Write(DigestWriter w, MtdcDcLine l)
        {
            w.Begin(Info.Name);
            w.Field("FromDcBus"); w.I32(l.FromDcBus);
            w.Field("ToDcBus"); w.I32(l.ToDcBus);
            w.Field("ResistanceOhms"); w.F64(l.ResistanceOhms);
        }
    }

    private static class MtdcLinkShape
    {
        public static readonly ShapeInfo Info = new(typeof(MtdcLink), "mtdc-link",
            ["Name", "Mode", "VoltageConverterBus", "Converters", "DcBuses", "Lines"], []);

        public static void Write(DigestWriter w, MtdcLink l)
        {
            w.Begin(Info.Name);
            w.Field("Name"); w.Str(l.Name);
            w.Field("Mode"); w.Enum(l.Mode);
            w.Field("VoltageConverterBus"); w.I32(l.VoltageConverterBus);
            w.Field("Converters"); w.List(l.Converters, MtdcConverterShape.Write);
            w.Field("DcBuses"); w.List(l.DcBuses, MtdcDcBusShape.Write);
            w.Field("Lines"); w.List(l.Lines, MtdcDcLineShape.Write);
        }
    }

    private static class FactsShape
    {
        public static readonly ShapeInfo Info = new(typeof(FactsDevice), "facts",
            ["Name", "Mode", "SendingBus", "TerminalBus", "PdesMw", "QdesMvar", "VsetPu", "ShuntMaxMva", "BridgeMaxMw",
             "TerminalVminPu", "TerminalVmaxPu", "SeriesVmaxPu", "SeriesImaxMva", "RmpctPercent"], []);

        public static void Write(DigestWriter w, FactsDevice f)
        {
            w.Begin(Info.Name);
            w.Field("Name"); w.Str(f.Name);
            w.Field("Mode"); w.Enum(f.Mode);
            w.Field("SendingBus"); w.I32(f.SendingBus);
            w.Field("TerminalBus"); w.I32(f.TerminalBus);
            w.Field("PdesMw"); w.F64(f.PdesMw);
            w.Field("QdesMvar"); w.F64(f.QdesMvar);
            w.Field("VsetPu"); w.F64(f.VsetPu);
            w.Field("ShuntMaxMva"); w.F64(f.ShuntMaxMva);
            w.Field("BridgeMaxMw"); w.F64(f.BridgeMaxMw);
            w.Field("TerminalVminPu"); w.F64(f.TerminalVminPu);
            w.Field("TerminalVmaxPu"); w.F64(f.TerminalVmaxPu);
            w.Field("SeriesVmaxPu"); w.F64(f.SeriesVmaxPu);
            w.Field("SeriesImaxMva"); w.F64(f.SeriesImaxMva);
            w.Field("RmpctPercent"); w.F64(f.RmpctPercent);
        }
    }

    private static class SvcShape
    {
        public static readonly ShapeInfo Info = new(typeof(StaticVarCompensator), "svc",
            ["Bus", "BminMvar", "BmaxMvar", "BinitMvar", "VloPu", "VhiPu", "Name", "RmpctPercent"], []);

        public static void Write(DigestWriter w, StaticVarCompensator s)
        {
            w.Begin(Info.Name);
            w.Field("Bus"); w.I32(s.Bus);
            w.Field("BminMvar"); w.F64(s.BminMvar);
            w.Field("BmaxMvar"); w.F64(s.BmaxMvar);
            w.Field("BinitMvar"); w.F64(s.BinitMvar);
            w.Field("VloPu"); w.F64(s.VloPu);
            w.Field("VhiPu"); w.F64(s.VhiPu);
            w.Field("Name"); w.Str(s.Name);
            w.Field("RmpctPercent"); w.F64(s.RmpctPercent);
        }
    }

    private static class InductionShape
    {
        public static readonly ShapeInfo Info = new(typeof(InductionMachine), "induction",
            ["Bus", "Name", "PowerCode", "ScheduledMw", "MBase", "RatedKv", "RaPu", "XaPu", "XmPu", "R1Pu", "X1Pu"], []);

        public static void Write(DigestWriter w, InductionMachine i)
        {
            w.Begin(Info.Name);
            w.Field("Bus"); w.I32(i.Bus);
            w.Field("Name"); w.Str(i.Name);
            w.Field("PowerCode"); w.Enum(i.PowerCode);
            w.Field("ScheduledMw"); w.F64(i.ScheduledMw);
            w.Field("MBase"); w.F64(i.MBase);
            w.Field("RatedKv"); w.F64(i.RatedKv);
            w.Field("RaPu"); w.F64(i.RaPu);
            w.Field("XaPu"); w.F64(i.XaPu);
            w.Field("XmPu"); w.F64(i.XmPu);
            w.Field("R1Pu"); w.F64(i.R1Pu);
            w.Field("X1Pu"); w.F64(i.X1Pu);
        }
    }

    private static class FlowControlShape
    {
        public static readonly ShapeInfo Info = new(typeof(TransformerFlowControl), "flow-control",
            ["Transformer", "FromBus", "Kind", "FlowMin", "FlowMax", "Min", "Max", "Step", "ImpedanceCorrection"], []);

        public static void Write(DigestWriter w, TransformerFlowControl t)
        {
            w.Begin(Info.Name);
            w.Field("Transformer"); w.Str(t.Transformer);
            w.Field("FromBus"); w.I32(t.FromBus);
            w.Field("Kind"); w.Enum(t.Kind);
            w.Field("FlowMin"); w.F64(t.FlowMin);
            w.Field("FlowMax"); w.F64(t.FlowMax);
            w.Field("Min"); w.F64(t.Min);
            w.Field("Max"); w.F64(t.Max);
            w.Field("Step"); w.F64(t.Step);
            w.Field("ImpedanceCorrection"); w.Opt(t.ImpedanceCorrection, TapCorrectionShape.Write);
        }
    }

    private static class MutualShape
    {
        public static readonly ShapeInfo Info = new(typeof(ZeroSequenceMutual), "zero-sequence-mutual",
            ["BranchA", "FromA", "ToA", "BranchB", "FromB", "ToB", "RPu", "XPu"], []);

        public static void Write(DigestWriter w, ZeroSequenceMutual z)
        {
            w.Begin(Info.Name);
            w.Field("BranchA"); w.I32(z.BranchA);
            w.Field("FromA"); w.I32(z.FromA);
            w.Field("ToA"); w.I32(z.ToA);
            w.Field("BranchB"); w.I32(z.BranchB);
            w.Field("FromB"); w.I32(z.FromB);
            w.Field("ToB"); w.I32(z.ToB);
            w.Field("RPu"); w.F64(z.RPu);
            w.Field("XPu"); w.F64(z.XPu);
        }
    }

    private static class AssetDynamicsShape
    {
        public static readonly ShapeInfo Info = new(typeof(AssetDynamicsModel), "asset-dynamics", ["Library", "Bindings"], []);

        public static void Write(DigestWriter w, AssetDynamicsModel a)
        {
            w.Begin(Info.Name);
            w.Field("Library"); w.Opt(a.Library, AssetLibraryShape.Write);
            w.Field("Bindings"); w.Opt(a.Bindings, AssetBindingSetShape.Write);
        }
    }

    private static class AssetLibraryShape
    {
        // A library is a map by class name (case-insensitive), so its classes are written sorted by the ordinal order of
        // their names: the order the file listed them in does not change what the library is.
        public static readonly ShapeInfo Info = new(typeof(AssetClassLibrary), "asset-library", ["Classes"], ["Count"]);

        public static void Write(DigestWriter w, AssetClassLibrary l)
        {
            w.Begin(Info.Name);
            w.Field("Classes");
            AssetClass[] classes = l.Classes.ToArray();
            Array.Sort(classes, static (a, b) => string.CompareOrdinal(a.Name, b.Name));
            w.List(classes, AssetClassShape.Write);
        }
    }

    private static class AssetClassShape
    {
        public static readonly ShapeInfo Info = new(typeof(AssetClass), "asset-class",
            ["Name", "Kind", "Mode", "Params", "Provenance"], []);

        public static void Write(DigestWriter w, AssetClass c)
        {
            w.Begin(Info.Name);
            w.Field("Name"); w.Str(c.Name);
            w.Field("Kind"); w.Enum(c.Kind);
            w.Field("Mode"); w.Str(c.Mode);
            w.Field("Params"); w.Map(c.Params, static (x, v) => x.F64(v));
            w.Field("Provenance"); w.Map(c.Provenance, AssetProvenanceShape.Write);
        }
    }

    private static class AssetProvenanceShape
    {
        public static readonly ShapeInfo Info = new(typeof(AssetClassProvenance), "provenance", ["Tag", "Note"], []);

        public static void Write(DigestWriter w, AssetClassProvenance p)
        {
            w.Begin(Info.Name);
            w.Field("Tag"); w.Enum(p.Tag);
            w.Field("Note"); w.Str(p.Note);
        }
    }

    private static class AssetBindingSetShape
    {
        // Rules are resolved in order (exact rules, then prefix wildcards, each in file order), so their order is kept.
        public static readonly ShapeInfo Info = new(typeof(AssetBindingSet), "asset-bindings", ["Rules"], ["RuleCount"]);

        public static void Write(DigestWriter w, AssetBindingSet s)
        {
            w.Begin(Info.Name);
            w.Field("Rules"); w.List(s.Rules, AssetBindingShape.Write);
        }
    }

    private static class AssetBindingShape
    {
        public static readonly ShapeInfo Info = new(typeof(AssetBinding), "asset-binding", ["MatchType", "ClassName"], []);

        public static void Write(DigestWriter w, AssetBinding b)
        {
            w.Begin(Info.Name);
            w.Field("MatchType"); w.Str(b.MatchType);
            w.Field("ClassName"); w.Str(b.ClassName);
        }
    }

    private static class ProtectionModelShape
    {
        public static readonly ShapeInfo Info = new(typeof(ProtectionModel), "protections", ["Library", "Instances"], []);

        public static void Write(DigestWriter w, ProtectionModel p)
        {
            w.Begin(Info.Name);
            w.Field("Library"); w.Opt(p.Library, AssetLibraryShape.Write);
            w.Field("Instances"); w.List(p.Instances, ProtectionInstanceShape.Write);
        }
    }

    private static class ProtectionInstanceShape
    {
        public static readonly ShapeInfo Info = new(typeof(ProtectionInstance), "protection",
            ["Name", "ClassName", "MonitorBus", "CapacityMw", "TargetBranch"], []);

        public static void Write(DigestWriter w, ProtectionInstance p)
        {
            w.Begin(Info.Name);
            w.Field("Name"); w.Str(p.Name);
            w.Field("ClassName"); w.Str(p.ClassName);
            w.Field("MonitorBus"); w.I32(p.MonitorBus);
            w.Field("CapacityMw"); w.F64(p.CapacityMw);
            w.Field("TargetBranch"); w.Str(p.TargetBranch);
        }
    }

    private static class UnitProtectionSetShape
    {
        // The authored classes and unit blocks are the content; Resolved is computed from them by the set's constructor.
        public static readonly ShapeInfo Info = new(typeof(UnitProtectionSet), "unit-protection", ["Classes", "Units"], ["Resolved"]);

        public static void Write(DigestWriter w, UnitProtectionSet s)
        {
            w.Begin(Info.Name);
            w.Field("Classes"); w.List(s.Classes, UnitProtectionClassShape.Write);
            w.Field("Units"); w.List(s.Units, UnitProtectionAssignmentShape.Write);
        }
    }

    private static class UnitProtectionClassShape
    {
        public static readonly ShapeInfo Info = new(typeof(UnitProtectionClass), "unit-protection-class",
            ["Name", "Description", "Layer"], []);

        public static void Write(DigestWriter w, UnitProtectionClass c)
        {
            w.Begin(Info.Name);
            w.Field("Name"); w.Str(c.Name);
            w.Field("Description"); w.Str(c.Description);
            w.Field("Layer"); w.Opt(c.Layer, UnitProtectionLayerShape.Write);
        }
    }

    private static class UnitProtectionAssignmentShape
    {
        public static readonly ShapeInfo Info = new(typeof(UnitProtectionAssignment), "unit-protection-unit",
            ["Unit", "ClassName", "Layer", "Reason"], []);

        public static void Write(DigestWriter w, UnitProtectionAssignment u)
        {
            w.Begin(Info.Name);
            w.Field("Unit"); w.Str(u.Unit);
            w.Field("ClassName"); w.Str(u.ClassName);
            w.Field("Layer"); w.Opt(u.Layer, UnitProtectionLayerShape.Write);
            w.Field("Reason"); w.Str(u.Reason);
        }
    }

    private static class UnitProtectionLayerShape
    {
        public static readonly ShapeInfo Info = new(typeof(UnitProtectionLayer), "unit-protection-layer",
            ["Settings", "Provenance", "RocofPreset", "InterfacePreset"], []);

        public static void Write(DigestWriter w, UnitProtectionLayer l)
        {
            w.Begin(Info.Name);
            w.Field("Settings"); w.Map(l.Settings, static (x, v) => x.F64(v));
            w.Field("Provenance"); w.Map(l.Provenance, AssetProvenanceShape.Write);
            w.Field("RocofPreset"); w.Str(l.RocofPreset);
            w.Field("InterfacePreset"); w.Str(l.InterfacePreset);
        }
    }
}

/// <summary>The byte writer of <see cref="ModelDigest"/>: fixed-width little-endian, no text formatting, no culture.</summary>
internal sealed class DigestWriter
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly System.Buffers.ArrayBufferWriter<byte> _out = new(4096);

    public byte[] ToArray() => _out.WrittenSpan.ToArray();

    private void Byte(byte b) { _out.GetSpan(1)[0] = b; _out.Advance(1); }

    public void Begin(string shape) { Byte(0xFE); RawStr(shape); }

    public void Field(string name) { Byte(0xFD); RawStr(name); }

    public void I32(int v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, v);
        _out.Write(b);
    }

    public void F64(double v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(b, BitConverter.DoubleToInt64Bits(v));
        _out.Write(b);
    }

    public void F64(double? v)
    {
        if (v is double d) { Byte(1); F64(d); } else Byte(0);
    }

    public void Bool(bool v) => Byte(v ? (byte)1 : (byte)0);

    public void Bool(bool? v) => Byte(v switch { null => (byte)2, true => (byte)1, false => (byte)0 });

    public void Str(string? s)
    {
        if (s is null) { Byte(0); return; }
        Byte(1);
        RawStr(s);
    }

    public void Enum<T>(T v) where T : struct, System.Enum =>
        Str(System.Enum.GetName(v) ?? "#" + Convert.ToInt64(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));

    public void Enum<T>(T? v) where T : struct, System.Enum
    {
        if (v is T t) { Byte(1); Enum(t); } else Byte(0);
    }

    public void Opt<T>(T? v, Action<DigestWriter, T> write) where T : class
    {
        if (v is null) { Byte(0); return; }
        Byte(1);
        write(this, v);
    }

    public void OptValue<T>(T? v, Action<DigestWriter, T> write) where T : struct
    {
        if (v is T t) { Byte(1); write(this, t); } else Byte(0);
    }

    public void List<T>(IReadOnlyList<T>? items, Action<DigestWriter, T> write)
    {
        if (items is null) { Byte(0); return; }
        Byte(1);
        I32(items.Count);
        for (int i = 0; i < items.Count; i++) write(this, items[i]);
    }

    /// <summary>A map: its entries in the ordinal order of their keys, whatever order it holds them in.</summary>
    public void Map<T>(IReadOnlyDictionary<string, T>? map, Action<DigestWriter, T> write)
    {
        if (map is null) { Byte(0); return; }
        Byte(1);
        string[] keys = map.Keys.ToArray();
        Array.Sort(keys, StringComparer.Ordinal);
        for (int i = 1; i < keys.Length; i++)
            if (string.Equals(keys[i - 1], keys[i], StringComparison.Ordinal))
                throw new InvalidDataException($"A map holds the key '{keys[i]}' twice; its digest would be ambiguous.");
        I32(keys.Length);
        foreach (string k in keys) { RawStr(k); write(this, map[k]); }
    }

    private void RawStr(string s)
    {
        byte[] bytes = Strict.GetBytes(s);
        I32(bytes.Length);
        _out.Write(bytes);
    }
}
