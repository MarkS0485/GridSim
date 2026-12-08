using System.Diagnostics.CodeAnalysis;

// CA2201 (reserved exception types) stays an error everywhere (.editorconfig: "fix the code, don't suppress"). This one
// test is the exception: it asserts that CliExit.IsInternalFault classifies the runtime's own defect exceptions
// (NullReferenceException, IndexOutOfRangeException) as internal faults (#268), so it has to construct them. Scoped to
// that one member; the test itself is unchanged.
[assembly: SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
    Justification = "#268: the test constructs the runtime's defect exceptions to check how CliExit classifies them; nothing is raised.",
    Scope = "member", Target = "~M:GridSim.Tests.CliExitTests.Bug268_internal_fault_is_told_apart_from_a_refusal_by_type")]
