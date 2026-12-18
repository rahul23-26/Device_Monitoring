# Universal devices: what was built against the 14 requirements

This page answers, requirement by requirement, what the platform does for devices of every kind, where the code is, what proves it, and what is not done.
State: **Done** = built and covered by a passing test. **Partly** = the gap is named. **Not built** = said plainly.

Code paths are relative to `src/` unless they start with another folder; `console` is `frontend/edge-ai-dashboard/src/app/`.

## The three kinds of device

| Integration mode | Label in the console | Runs a model | Reached through |
|------------------|----------------------|--------------|-----------------|
| `NATIVE_EDGE_AGENT` | Edge agent | Yes, itself (**Direct execution**) | The agent: enrolment, certificate, heartbeat, MQTT |
| `PROTOCOL_CONNECTED_DEVICE` | Protocol-connected device | No; its gateway does (**Gateway execution**) | An adapter for an industrial protocol, e.g. Modbus |
| `EXTERNAL_ADAPTER_DEVICE` | External adapter | No; its gateway does | An adapter for its own interface, e.g. HTTP or MQTT with JSON |

Every device page also says **Real device**, **Simulation/test device** or "No data yet", and every capability nobody has supplied is shown as **Capability unknown**.

## Status per requirement

| # | Requirement | State | What exists | Proof |
|---|-------------|-------|-------------|-------|
| 1 | Device categories, configurable | Done | 12 categories and 31 device types are seed rows (`database/07_seed_data/004_device_taxonomy.sql`). No code names a category; administrators add categories and types in Devices > Device Registry > Categories & Types | `UniversalRegistryApiTests.Categories_come_from_the_database_and_an_administrator_adds_more` |
| 2 | Universal registry | Done | Device code, name, category, type, manufacturer, model and serial number, firmware, connection type, protocols, location, integration mode, status, health, last communication. Several projects per device with site and location; gateway and part-of relationships; device groups as before | `A_device_without_the_agent_is_registered_with_gateway_project_and_its_limits` |
| 3 | Integration layer with adapters | Partly | One adapter contract (`EdgeAI.Integration/Contracts.cs`), three adapters: Modbus TCP (and RTU through a converter), MQTT with JSON, HTTP with JSON. Other protocols are listed as "Not included". The contract for new ones: [adapter SDK](adapter-sdk.md) | `EdgeAI.Integration.Tests` (31 tests against test servers on the loopback interface) |
| 4 | Three execution modes | Done | Stored per device; only `NATIVE_EDGE_AGENT` can run a model itself. A registered device without the agent gets `local_ai_execution=false` and the device class `NO_RUNTIME`, which runs no model format | `Integration_modes_have_stable_codes_and_only_the_agent_runs_models` |
| 5 | Capability discovery with origin | Done | Each capability has an origin (Discovered, Manufacturer, Administrator, Unverified) and a time. The agent's hardware is recorded at enrolment and its ONNX Runtime with every heartbeat; adapters discover identity and metrics | `RuntimeReportTests`, `UniversalRegistryApiTests` |
| 6 | Model registry with real ONNX metadata | Done | At upload the file itself is read: IR version, opsets, operators, inputs, outputs, external data; checked against what was entered. Packages stay in file storage, not in PostgreSQL | `The_uploaded_file_is_read_and_compatibility_follows_what_is_known_never_what_is_assumed`, `A_file_that_differs_from_its_registration_is_reported_and_never_called_compatible` |
| 7 | Compatibility engine with five results | Done | Runtime, ONNX Runtime version against the model's operator set (published table up to 1.20), operators, architecture, operating system, memory, storage, execution provider, external files, input data and the way to the data. An unknown fact gives `COMPATIBILITY_UNKNOWN`, never compatible | `RuntimeSupportTests` (12), API tests above |
| 8 | Direct and gateway deployment | Partly | Direct: the existing rollout with canary and rollback. Gateway: the check names the gateway that would run the model, and a gateway is never stored as the source of a reading. **Not built**: the agent does not host adapters and does not run a model on behalf of the devices behind it. See below | `A_gateway_is_never_the_source_of_the_values_it_collects` |
| 9 | Canonical telemetry and mapping | Done | Every reading becomes the envelope of schema version 1 (`EdgeAI.Integration/Telemetry.cs`) in `device_readings`. A mapping per device and model input turns metrics into the model's input in its order, with scale, offset, unit, limits and the oldest value allowed. The original message is kept only when switched on | `Builds_the_input_in_the_order_of_the_mapping_from_the_newest_values`, `Gives_no_input_and_every_reason_when_values_are_missing_stale_bad_or_in_the_wrong_unit` |
| 10 | Health per kind of device | Done | Agent devices: CPU, memory, storage and the results waiting to be sent, as the agent reports them. Adapter devices: connection state, last reading, reconnects, timeouts, failed and missed reads. Gateways: the devices behind them and how many of them it reads; broker, runtime and synchronisation state of a gateway are listed as "Not available" because the agent does not report them yet. What a kind cannot report is listed as "Not available"; a failed read has no value | `An_adapter_reads_a_device_and_a_value_that_cannot_be_read_is_stored_without_a_value`, console `registry-pages.spec.ts` |
| 11 | Standard error model | Partly | One form for every error: category, severity, code, readable message, original text, device, gateway, model, deployment, times, reference, state (Open, Acknowledged, Resolved), with filters. Adapter errors are written; errors reported by the agent are not yet copied into it | `A_device_that_does_not_answer_gives_an_error_in_the_common_form_which_can_be_acknowledged` |
| 12 | Several projects, isolated | Partly | Projects belong to an organisation; organisations are isolated by the existing filters on every query. Inside an organisation a project groups and filters, it does not restrict who sees what | API tests above |
| 13 | Database | Done | 22 new tables in migrations 0006 and 0007, nothing dropped, foreign keys, indexes, checks, UTC timestamps, organisation column on owned rows. Scripts in `database/` | `SchemaIntegrityTests`, `ModelSnapshotTests` |
| 14 | Console screens | Done, with the gap of 8 | Listed below | console tests (96) |

## Tables of requirement 13

The spec names 30 tables. 22 are new, 7 existed, 1 exists under another name:

- New: `projects`, `project_devices`, `device_categories`, `device_types`, `manufacturers`, `device_relationships`, `gateways`, `gateway_sync_history`, `device_capabilities`, `device_protocols`, `device_adapter_configurations`, `device_connections`, `device_readings`, `device_health_history`, `device_errors`, `adapter_errors`, `model_metadata`, `model_inputs`, `model_outputs`, `model_validation_results`, `model_device_compatibility`, `device_input_mappings`.
- Existing: `devices` (new columns), `device_groups`, `models`, `model_versions`, `deployment_campaigns`, `deployment_targets`, `deployment_history`, `inference_telemetry`, `device_telemetry`, `audit_logs`.
- `device_group_members` is the existing `device_group_mapping`.
- `gateway_sync_history` exists but nothing writes to it yet: it belongs to gateway execution, which is not built.

## Console screens of requirement 14

| # | Screen | Where |
|---|--------|-------|
| 1 | Project management | Devices > Projects |
| 2, 3 | Device categories and types (and manufacturers) | Devices > Device Registry > Categories & Types |
| 4 | Universal device registry | Devices > Device Registry |
| 5 | Registration wizard | Device Registry > Register Device (devices without the agent; agent devices use Add Device) |
| 6 | Capability discovery | Device page > Capabilities > Run Discovery |
| 7 | Relationships and gateway mapping | Device page > Gateway & Parts |
| 8 | Protocols and adapters | Device Registry > Protocols & Adapters; per device: Connection |
| 9, 10 | Model registry, details and inspection | Models > Model Registry; the model page shows what was read from the file |
| 11 | Compatibility checker | Models > Compatibility Checker |
| 12 | Direct/gateway deployment wizard | Deployments > Create Deployment, **direct only**. Gateway deployment is not offered because the agent cannot do it yet |
| 13 | Deployment monitoring | Deployments > Rollout Monitoring |
| 14 | Device health | Device page > Health |
| 15 | Error center | Monitoring > Error Center |
| 16 | Inference monitoring | Monitoring > Inference Monitoring |
| 17 | Audit logs | Administration > Audit Logs, with the new actions in words |

All new texts are in English and Hindi (`console core/texts.registry.hi.ts`).

## Gateway execution: what is missing

Requirement 8 lists nine steps for a gateway deployment. Built: choosing and checking the gateway (compatibility check), reading the source device (on the platform, by `AdapterHost`), turning its data into the model input (mapping), keeping results and readings in the name of the source device, and monitoring the device and the gateway separately.
Not built: deploying the model to the gateway **for** another device and running it there on that device's data. The agent would need to host adapters and the mapping, and report inference results with the source device. Until then the compatibility check reports this as `data_source_connectivity`, and no screen offers it.

## Security notes

- Adapter settings name secrets; values come from the configuration section `AdapterSecrets` (environment or Vault) and are never stored, returned or logged.
- Only `devices.manage` may enter the address a device is read from, and the platform connects there from the server. Give that permission accordingly.
- Every change through these screens is written to the audit log.
