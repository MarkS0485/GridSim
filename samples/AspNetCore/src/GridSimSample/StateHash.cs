using System.Buffers.Binary;
using System.Security.Cryptography;

namespace GridSimSample;

/// <summary>
/// The result hash of a power flow: SHA-256 over the IEEE 754 bits of the solved state, in a fixed order. Two results
/// have the same hash only when every number is the same to the last bit. It covers exactly the fields
/// <c>gridsim rpc solve</c> returns, so a result computed in process and one read back from the socket hash alike, and
/// the Python client in <c>clients/python</c> computes the same hash.
/// </summary>
public static class StateHash
{
    /// <summary>Hash a solved state given as its columns.</summary>
    public static string Of(bool converged, int iterations, double maxMismatchPu, double lossMw, double lossMvar,
        IReadOnlyList<int> busIds, IReadOnlyList<double> vmPu, IReadOnlyList<double> vaDeg,
        IReadOnlyList<double> pInjMw, IReadOnlyList<double> qInjMvar)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] eight = new byte[8];
        void Long(long v) { BinaryPrimitives.WriteInt64LittleEndian(eight, v); sha.AppendData(eight); }
        void Double(double d) => Long(BitConverter.DoubleToInt64Bits(d));

        Long(converged ? 1 : 0);
        Long(iterations);
        Double(maxMismatchPu);
        Double(lossMw);
        Double(lossMvar);
        Long(busIds.Count);
        foreach (int id in busIds) Long(id);
        foreach (IReadOnlyList<double> column in new[] { vmPu, vaDeg, pInjMw, qInjMvar })
            foreach (double d in column) Double(d);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    /// <summary>Hash an in-process result.</summary>
    public static string Of(GridSim.Core.PowerFlow.PowerFlowResult r) =>
        Of(r.Converged, r.Iterations, r.MaxMismatch, r.TotalLossMw, r.TotalLossMvar, r.BusIds, r.Vm, r.VaDeg, r.PInjMw, r.QInjMvar);
}
