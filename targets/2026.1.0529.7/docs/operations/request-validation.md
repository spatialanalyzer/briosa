# Request validation

Before Briosa queues an MP command, it reads the request field by field and
checks what the operation needs: required fields, non-blank names, non-empty
lists, exact list lengths, number ranges, and supported choices. A request that
fails one of these checks never reaches SpatialAnalyzer.

## The failure

A validation failure returns:

| Part | Value |
| --- | --- |
| gRPC status | `INVALID_ARGUMENT` |
| Status text | `The request is invalid.` |
| `OperationError.kind` | `OPERATION_FAILURE_KIND_VALIDATION` |
| `OperationError.diagnostic_code` | `request-validation-failed` |
| `OperationError.execution_disposition` | `EXECUTION_DISPOSITION_NOT_STARTED` |
| `OperationError.recovery_guidance` | `RECOVERY_GUIDANCE_NONE` |
| `OperationError.replay_guidance` | `REPLAY_GUIDANCE_DO_NOT_REPLAY` |

The `OperationError` travels in the `briosa-operation-error-bin` trailer, as
for every other typed failure. Nothing ran, so correcting the request and
sending it again is safe. Sending the same request again fails the same way.

Admission runs first. The active policy decides from the operation's reviewed
classification and, for an operation with request options, from the options the
request turns on, such as `show_results_dialog`; see
[request options](command-policy-and-auditing.md#request-options). A request that
the policy denies, or that arrives while the worker is not ready or the queue is
full, fails for that reason before its fields are validated, so it carries no
validation detail.

For the [typed item inputs](typed-item-inputs.md) and [TCP fixture
operations](tcp-fixtures.md), choose one encoding per reference. Supplying
both fields, or putting entries in both lists, fails validation before
dispatch. The conflict belongs to the pair, so it has no single-field
detail. The CLI and MCP can name the conflicting fields from the submitted
request. For example, send either `relationship_name` or `relationship_item`
to `GetRelationshipType`. Only the optional template on `MakeNewSaReport`
allows you to omit both alternatives.

## Which field

Server 0.10.2 and later also set `OperationError.request_validation`, a
`RequestValidationDetails` that names the first field the server found invalid
and the check it failed. Everything else about the failure is unchanged from
Server 0.10.0 and 0.10.1. Earlier servers do not send it, and clients built for
them ignore it.

`field_path` is the field's protobuf name, with the names of the enclosing
message fields before it, separated by dots, from the request message down:

| Request | `field_path` | `constraint` |
| --- | --- | --- |
| `ScaleObjectsRequest` without `scale_factor` | `scale_factor` | `REQUIRED` |
| `ScaleObjectsRequest` with no `objects` | `objects` | `NOT_EMPTY` |
| `GetPointNotesRequest` whose `point.target_name` is `"  "` | `point.target_name` | `NOT_BLANK` |
| `ConstructFrameRequest` whose transform has 15 values | `transform_in_working_coordinates.values` | `ELEMENT_COUNT` |
| `ScaleObjectsRequest` with an `objects` entry whose `object_type` is unknown | `objects.object_type` | `SUPPORTED_CHOICE` |
| `ShowHidePointsRequest` with a collection name ending in a colon | `point_names.collection_name` | `SUPPORTED_CHOICE` |
| `DeleteItemsRequest` with a whitespace-only item name | `item_list.item_name` | `NOT_BLANK` |

A path through a repeated message field names the element's field without an
index, so `objects.object_type` means some entry of `objects`. The constraints
are:

| `constraint` | The field must |
| --- | --- |
| `REQUIRED` | be set. It is a message, or a field with explicit presence, that this operation needs. Some fields are needed only when another field turns on the behavior that uses them, such as `reference_object` when cloud clipping is enabled. |
| `NOT_BLANK` | contain a character other than whitespace. An unset string reads as empty, so it can fail this check instead of `REQUIRED`. |
| `NOT_EMPTY` | have at least one element. |
| `ELEMENT_COUNT` | have the exact number of elements its value needs, such as 16 for a transform. |
| `RANGE` | be a number the target accepts, such as 0 to 255 for a color channel or a font size. |
| `SUPPORTED_CHOICE` | hold a choice this operation supports on this target. For an enum, a number the schema does not define and a value the operation does not accept fail. Each operation decides whether `UNSPECIFIED` fails: some read it as the operation's default, as `ScaleObjectsRequest` does for the `object_type` of an `objects` entry, and others reject it. A string that names a target choice fails for a name the target does not define. A Boolean fails for a value the operation cannot carry out on this target, such as `true` for `json_file.embedded_file` in `GenerateGeneralMeshRequest`, whose JSON file can only be an external path. |
| `ONEOF_REQUIRED` | set one field of its oneof. The path names the message that holds the oneof, such as `report_output_options` without `external_path` or `embedded_file`. |

The SDK joins reference-list components and embedded report destinations with
`::`. A component containing `::` or beginning or ending with `:` can change
where one name ends and the next begins. The server reports `SUPPORTED_CHOICE`
on that component, such as `report_output_options.embedded_file.file_name`.
A single interior colon is allowed. This rule leaves separately passed
single-reference components and external report paths unchanged.

The two datum measurement operations accept only object types in
`datum.item_type`. An item-only type such as `EVENT` fails with
`SUPPORTED_CHOICE`. In delete lists, each `object_names.object_name` in
`DeleteObjects` and each `item_list.item_name` in `DeleteItems` must contain
at least one non-whitespace character.

A newer server can send a constraint that an older client does not know. The
path still names the field.

The server stops at the first invalid field it finds, in the order it reads the
request, which is not necessarily field-number order. A request can have more
than one invalid field, so a corrected request can fail again on another one.

`request_validation` is absent when the failed check does not belong to one
field. For example, a request that cannot be encoded for the worker fails with
diagnostic `request-encoding-rejected` and no detail. On Server 0.10.2 and
later, a malformed `briosa-caller-restriction` header fails with diagnostic
`caller-restriction-invalid` and no detail, because the header is not a request
field; see [caller restriction](command-policy-and-auditing.md#caller-restriction).
A client must treat an absent detail as normal.

## No request values

The detail holds field names from the protobuf schema and a constraint, never
the value the request sent. The server publishes a path only when it resolves,
field by field, to a field of the operation's request message and the constraint
fits that field, and only for a failure that the request mapping itself reported.
The status text stays fixed.

The detail does not change what the server records. The audit event of a failed
request records the operation, timing, execution disposition, gRPC status, and
diagnostic code. The request span carries the operation and the gRPC status, and
the request metrics carry the same two tags. None of them records the field path
or a request value. See [server observability](server-observability.md) and
[command policy and auditing](command-policy-and-auditing.md#audit-events).
