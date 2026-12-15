# Transform utility commands

The [construction protobuf contract](../../proto/briosa/construction_operations.proto) defines these typed `ConstructionOperations` RPCs:

| Task | RPCs |
| --- | --- |
| Read or calculate a transform | `GetWorkingTransformOfObjectFixedXyz`, `InvertTransform`, `MakeTransformFromDoublesFixedXyz`, `MakeTransformFromDoublesEulerParameters` |
| Decompose a transform into doubles | `DecomposeTransformIntoDoublesFixedXyz`, `DecomposeTransformIntoDoublesEulerXyz`, `DecomposeTransformIntoDoublesEulerZyx`, `DecomposeTransformIntoDoublesEulerZxz`, `DecomposeTransformIntoDoublesEulerZyz` |
| Decompose a transform into vectors | `DecomposeTransformIntoVectorsFixedXyz`, `DecomposeTransformIntoVectorsOriginAndAxes` |
| Decompose a world transform operator | `DecomposeWorldTransformOperatorIntoDoublesFixedXyzInWorld`, `DecomposeWorldTransformOperatorIntoVectorsFixedXyzInWorld` |

A transform contains exactly 16 values. In Server 0.14.0 the world-transform operator requires both the transform and `scale_factor`. Send `1.0` for unit scale. Server 0.13.1 supplied `1.0` when the scale was absent. See the [upgrade guide](../../../../docs/development/contract-major-4.md). Decomposition results expose the MP output arguments in their documented order, including the Euler convention in each RPC name.

The read/calculation commands are registered as read-only. The decomposition commands retain the exact-target MP state-mutation classification, so treat them as unsafe to replay. All commands require an MP-ready, single-tenant server. Portable fake-worker and generated-client tests cover typed bindings and result mapping. Deadline or cancellation after enqueue can leave completion unknown. Inspect the execution disposition before considering replay.

[Session 5](../testing/evidence/probe-session-5-2024.1.0508.5-2026-12-11.md)
ran the working-transform read (`c38-frame`) and the ZXZ and ZYZ
decompositions (probe 41). The other commands listed here still lack
licensed validation on this release.

## Second Z angle in ZXZ and ZYZ

`DecomposeTransformIntoDoublesEulerZxz` and
`DecomposeTransformIntoDoublesEulerZyz` each have two MP outputs named
`Euler Rz`. The SDK getter takes a name. On this release, the two reads
[returned the first angle twice](../testing/evidence/probe-session-5-2024.1.0508.5-2026-12-11.md)
even though the step succeeded with MP code 2. The resulting angles did
not reproduce the input rotation. [Session 6](../testing/evidence/probe-session-6-2024.1.0508.5-2026-12-13.md#euler-rotations-52) confirmed
the same failure and verified the first-column calculation below on two
rotations per sequence. The inverse controls independently agreed with it.

Briosa still reads all six outputs. It keeps the translation, the first Z
angle and the middle angle from the SDK. For `second_rz`, it checks the
rotation in the upper-left 3 × 3 block of the request, read row by row.
The angles are in degrees and the rotation order is
`Rz(first) · Rmiddle · Rz(second)`, where the middle axis is X or Y.

- If the three SDK angles reproduce every entry within `1e-9`, Briosa
  returns the SDK's second angle unchanged.
- Otherwise, Briosa removes the first and middle rotations from the
  input and computes the remaining Z angle from the first column, in
  the range −180° to 180°. If rounding prevents that angle from matching
  the input, Briosa uses both of the first two columns to estimate it.
  Either calculation must reproduce all nine entries within `1e-5`.
  The two-column calculation has only been tested with simulated SDK replies.
  At a singularity several angle triples can describe the same rotation.
  The result keeps the first angle the SDK chose.
- A refused or missing getter still fails the call. An unverifiable
  rotation after a successful step returns `DataLoss` with
  `result-mapping-failed`. The output retrieval states record the
  getter calls, even when Briosa calculated the public second angle.
  The step completed. Do not replay it.

Keep full precision when supplying the rotation. Rounding the matrix to
four decimal places can put an entry outside the `1e-5` tolerance.
If the rotation cannot be verified, the call returns no result, including
no translation or partial set of angles. The execution details still
describe the completed step.

Briosa checks only the rotation and sends no extra MP step to decompose
the inverse. The other Euler operations are unchanged.

### Licensed reconstruction check

The corrected result is **at risk until checked on SpatialAnalyzer 2024.1.0508.5**.
Use [session 6](../testing/licensed-probe-session.md) with a separately
approved fresh scratch job and the packaged server for this release.
Run the public dry plan with `--phase public-api --probe 52 --dry-run`
and the session fixture manifest. Confirm that only probe 52 and its
setup are selected. Follow the public procedure with that same selection.
No frame-set import is required.

Require a completed run, successful setup and MP code 2 on both forward
and inverse calls for each of the two rotations in each sequence.
For all eight calls, require `shipped_outputs_rebuild_input=as-sent` and
`translation_zero=true`. For all four forward calls, also require
`rotation_discriminates=true`,
`convention=as-sent`, `second_rz_retrieval=distinct`,
and true matches for the first, middle and second angles. Require
`inverse_angles_rebuild_inverse=true` and
`complement_agrees_with_matrix=true` on the inverse controls. These
observations describe the public results. They cannot establish that the
SDK supplied two distinct angles. Record any missed check as an open gap.
