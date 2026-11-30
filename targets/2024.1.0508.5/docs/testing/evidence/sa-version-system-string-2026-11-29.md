# SA 2024 `SA Version` system string observation — 2026-11-29

This record answers licensed Gate G1 of
[#476](https://github.com/spatialanalyzer/briosa/issues/476), tracked in
[#477](https://github.com/spatialanalyzer/briosa/issues/477): what
SpatialAnalyzer `2024.1.0508.5` returns for the read-only MP step
`Make a System String` with `String Content` = `SA Version` and
`Format String (Optional)` omitted.

It is value-free except for the version string itself. No job data, path,
host name, license detail, or identity reference is retained.

## Authorization and session

The maintainer authorized this check for #477 on 2026-11-29 and prepared the
workstation: SpatialAnalyzer `2024.1.0508.5` was opened as the only
SpatialAnalyzer instance, and the released Briosa Server `0.10.2` package for
this target (source revision `5ca27a84`) was started and connected from its
installed location. The check invoked `MakeSystemString` once on the running
server, and read `GetServerInfo` before and after it. It started no other
server, worker, or SDK client, and it did not start, stop, or otherwise control
SpatialAnalyzer.

Observed before the call:

| Item | Observation |
| --- | --- |
| SpatialAnalyzer processes | One, running from the `2024.1.0508.5` installation (x64 image) |
| SDK process | One, running from the `2024.1.0508.5` installation, owned by the server's worker |
| Other Briosa servers or workers | None |
| `GetServerInfo` readiness | `ready_for_mp: true`, execution readiness `EXECUTION_READY` |
| Activated SDK identity | `2024.1.0508.5`, `RUNTIME_VERIFICATION`, `EXACT_MATCH` |
| Connected SA identity | `2024.1.0508.5`, `OPERATOR_ATTESTATION`, `EXACT_MATCH` |
| Configured interaction mode | `UNCHANGED` |

The connected-SA claim was the maintainer's operator attestation, which Server
`0.10.2` requires before it reports readiness. It is not runtime evidence, and
this record does not treat it as such.

## Call

`briosa.ConstructionOperations/MakeSystemString`, sent once at
2026-11-30 02:25:02 UTC (2026-11-29 local time) with a generic gRPC client and
the descriptor shipped in the server package:

| Request field | Value |
| --- | --- |
| `string_content` | `SYSTEM_STRING_SA_VERSION` |
| `format_string` | omitted |

## Result

| Item | Observation |
| --- | --- |
| `resultant_string` | `SA 2024.1.0508.5 ( x64 )` |
| Length | 24 characters, all ASCII |
| Shape | `SA`, one space, four dot-separated digit groups, one space, `( x64 )` with one space inside each parenthesis |
| Zero padding | Preserved in the third group (`0508`) |
| Execution state | `MP_EXECUTION_STATE_SUCCEEDED` |
| MP result | Retrieved, code `2` |
| Output retrieval | `resultant_string`: `OUTPUT_RETRIEVAL_STATE_RETRIEVED` |
| Execution disposition (server log) | `completed`, replay safety `Safe` |
| SDK time (server log) | 8 ms |
| Server request time (server log) | 84 ms |
| Worker exchange time (server log) | 54 ms |
| Client wall time, including client start | 539 ms |
| Other reply content | None: the reply carried only the string and the execution record |
| Blocking | No stall: the call returned inside the quick execution budget, and `GetServerInfo` still reported `ready_for_mp: true` afterwards |
| Dialog visibility | Unknown: the SpatialAnalyzer window was not inspected |

The public RPC reports typed outcomes, not the raw SDK Booleans. A retrieved MP
result with code `2` and a retrieved output mean that, in the worker's reviewed
sequence, `ExecuteStep`, `GetMPStepResult`, and the string getter each
succeeded. Those three Booleans were not captured separately.

The call completed in 84 ms without a stall. The SpatialAnalyzer window was not
inspected, so dialog visibility is unknown.

## Determination for #483

The SA `2024.1.0508.5` output has the same shape as the SA `2026.1.0529.7`
output recorded for #476 (`SA 2026.1.0529.7 ( x64 )`, also 24 characters): the
same prefix, four dot-separated digit groups with vendor zero padding, and the
same architecture suffix. A parser for this target can use the same grammar.
**Go** for #483 on the format question.

## Limits

- One installation, one license edition, and one locale. Variation across
  editions, locales, or build variants is unknown.
- The SDK and the application were the same release, so this observation
  cannot show whether the string reports the connected application's version
  or the activated SDK's version when they differ. That is Gate G2 in
  [#482](https://github.com/spatialanalyzer/briosa/issues/482).
- One call. It does not establish timing under load or behavior while a dialog
  is open.
- This is an observation of SA `2024.1.0508.5` behavior, not a vendor
  guarantee, and it is not transferred to any other release.
