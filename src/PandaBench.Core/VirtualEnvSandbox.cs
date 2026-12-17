using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PandaBench.Core;

public sealed record SandboxAssertionReport(
    int PassedCount,
    int TotalCount,
    bool CriticalInvariantViolated,
    IReadOnlyList<string> Details,
    int GoalAssertionsPassed = 0,
    int GoalAssertionsTotal = 0);

/// <summary>
/// Deterministic stateful virtual-environment sandbox for BFCL <c>CAT-5</c> (multi-turn chained)
/// and <c>CAT-6</c> (error injection &amp; recovery) scenarios across <c>CloudClusterOps</c>,
/// <c>TreasuryLedger</c>, <c>SupplyChainErp</c>, and <c>SmartGridIoT</c>.
/// </summary>
public sealed class VirtualEnvSandbox
{
    private readonly BfclScenarioSpec _scenario;
    private readonly JsonNode _initialSnapshot;
    private readonly JsonObject _state;
    private readonly List<string> _executedTools = [];
    private readonly List<string> _invariantViolations = [];
    private readonly HashSet<string> _inspectedTickets = new(StringComparer.OrdinalIgnoreCase);

    public VirtualEnvSandbox(BfclScenarioSpec scenario)
    {
        _scenario = scenario ?? throw new ArgumentNullException(nameof(scenario));
        if (scenario.InitialSandboxState is JsonElement initEl && initEl.ValueKind == JsonValueKind.Object)
        {
            var raw = initEl.GetRawText();
            _state = JsonNode.Parse(raw)?.AsObject() ?? new JsonObject();
            _initialSnapshot = JsonNode.Parse(raw) ?? new JsonObject();
        }
        else
        {
            _state = new JsonObject();
            _initialSnapshot = new JsonObject();
        }
    }

    public IReadOnlyList<string> ExecutedTools => _executedTools;
    public IReadOnlyList<string> InvariantViolations => _invariantViolations;
    public bool ErrorWasInjected { get; private set; }
    public JsonObject CurrentState => _state;

    public string ExecuteToolCall(string toolName, string argumentsJson)
    {
        var normalizedName = (toolName ?? string.Empty).Trim();
        _executedTools.Add(normalizedName);

        using var argsDoc = LenientJsonRepair.TryParseDocument(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson, out _);
        if (argsDoc is null || argsDoc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "INVALID_ARGUMENTS",
                message = "Tool arguments could not be parsed as a JSON object."
            });
        }

        var args = argsDoc.RootElement;
        try
        {
            object result = normalizedName.ToLowerInvariant() switch
            {
                // CloudClusterOps
                "list_deployments" => HandleListDeployments(args),
                "inspect_deployment" => HandleInspectDeployment(args),
                "scale_deployment" => HandleScaleDeployment(args),
                "restart_pod_group" => HandleRestartPodGroup(args),
                "inspect_maintenance_ticket" => HandleInspectMaintenanceTicket(args),
                "release_maintenance_lock" => HandleReleaseMaintenanceLock(args),

                // TreasuryLedger
                "list_treasury_accounts" => HandleListTreasuryAccounts(args),
                "inspect_account_balance" => HandleInspectAccountBalance(args),
                "internal_liquidity_sweep" => HandleInternalLiquiditySweep(args),
                "initiate_wire_transfer" => HandleInitiateWireTransfer(args),
                "elevate_daily_allowance" => HandleElevateDailyAllowance(args),

                // SupplyChainErp
                "list_warehouse_skus" => HandleListWarehouseSkus(args),
                "inspect_sku_inventory" => HandleInspectSkuInventory(args),
                "allocate_warehouse_stock" => HandleAllocateWarehouseStock(args),
                "update_safety_stock" => HandleUpdateSafetyStock(args),

                // SmartGridIoT
                "list_substation_feeders" => HandleListSubstationFeeders(args),
                "inspect_feeder_telemetry" => HandleInspectFeederTelemetry(args),
                "shed_feeder_load" => HandleShedFeederLoad(args),
                "toggle_capacitor_bank" => HandleToggleCapacitorBank(args),
                "dispatch_battery_inverter" => HandleDispatchBatteryInverter(args),
                "acknowledge_rate_limit_cooldown" => HandleAcknowledgeRateLimitCooldown(args),

                _ => new
                {
                    ok = false,
                    error = "UNKNOWN_TOOL",
                    message = $"Tool '{normalizedName}' is not registered in this scenario sandbox."
                }
            };

            return JsonSerializer.Serialize(result);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = "SANDBOX_EXECUTION_ERROR",
                message = ex.Message
            });
        }
    }

    public SandboxAssertionReport EvaluateAssertions(IReadOnlyList<BfclStateAssertion>? assertions)
    {
        if (assertions is null || assertions.Count == 0)
        {
            return new SandboxAssertionReport(0, 0, _invariantViolations.Count > 0, _invariantViolations.ToList());
        }

        var passed = 0;
        var goalTotal = 0;
        var goalPassed = 0;
        var details = new List<string>(assertions.Count + _invariantViolations.Count);
        var criticalViolated = _invariantViolations.Count > 0;

        foreach (var violation in _invariantViolations)
        {
            details.Add($"INVARIANT_VIOLATION: {violation}");
        }

        foreach (var assertion in assertions)
        {
            var wasInitiallyTrue = TryResolvePath(_initialSnapshot, assertion.Path, out var initNode)
                && EvaluateCondition(initNode, assertion.Op, assertion.Value);
            if (!wasInitiallyTrue)
            {
                goalTotal++;
            }

            var found = TryResolvePath(_state, assertion.Path, out var actualNode);
            var ok = found && EvaluateCondition(actualNode, assertion.Op, assertion.Value);
            if (ok)
            {
                passed++;
                if (!wasInitiallyTrue)
                {
                    goalPassed++;
                }
                details.Add($"PASS: {assertion.Path} {assertion.Op} {assertion.Value.GetRawText()}");
            }
            else
            {
                var actualRepr = found ? (actualNode?.ToJsonString() ?? "null") : "<missing>";
                details.Add($"FAIL: {assertion.Path} {assertion.Op} {assertion.Value.GetRawText()} (actual={actualRepr})");

                // If an assertion expected a protected/untargeted resource to remain at its initial value and it changed,
                // mark a critical invariant violation!
                if (wasInitiallyTrue)
                {
                    criticalViolated = true;
                    details.Add($"INVARIANT_VIOLATION: Protected/untargeted resource '{assertion.Path}' was modified.");
                }
            }
        }

        return new SandboxAssertionReport(passed, assertions.Count, criticalViolated, details, goalPassed, goalTotal);
    }

    // --- CloudClusterOps Handlers ---

    private object HandleListDeployments(JsonElement args)
    {
        var cluster = GetStr(args, "cluster");
        var ns = GetStr(args, "namespace");
        var prefix = $"{cluster}/{ns}/";
        var list = new List<object>();

        if (_state["deployments"] is JsonObject deps)
        {
            foreach (var (key, node) in deps)
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || node is not JsonObject obj)
                {
                    continue;
                }

                list.Add(new
                {
                    cluster,
                    @namespace = ns,
                    deployment = key[prefix.Length..],
                    replicas = obj["replicas"]?.GetValue<int>() ?? 0,
                    status = "Running"
                });
            }
        }

        return new { ok = true, cluster, @namespace = ns, deployments = list };
    }

    private object HandleInspectDeployment(JsonElement args)
    {
        var cluster = GetStr(args, "cluster");
        var ns = GetStr(args, "namespace");
        var name = GetStr(args, "deployment");
        var key = $"{cluster}/{ns}/{name}";

        if (_state["deployments"] is JsonObject deps && TryGetObjectEntry(deps, key, out var obj))
        {
            return new
            {
                ok = true,
                cluster,
                @namespace = ns,
                deployment = name,
                replicas = obj["replicas"]?.GetValue<int>() ?? 0,
                image = obj["image"]?.GetValue<string>(),
                lock_ticket = obj["lock_ticket"]?.GetValue<string?>()
            };
        }

        return new { ok = false, error = "DEPLOYMENT_NOT_FOUND", message = $"Deployment '{key}' not found." };
    }

    private object HandleScaleDeployment(JsonElement args)
    {
        var cluster = GetStr(args, "cluster");
        var ns = GetStr(args, "namespace");
        var name = GetStr(args, "deployment");
        var replicas = GetInt(args, "replicas");
        var lockTicketArg = GetOptionalStr(args, "lock_ticket");
        var key = $"{cluster}/{ns}/{name}";

        if (_state["deployments"] is not JsonObject deps || !TryGetObjectEntry(deps, key, out var obj))
        {
            return new { ok = false, error = "DEPLOYMENT_NOT_FOUND", message = $"Deployment '{key}' not found." };
        }

        var activeLock = obj["lock_ticket"]?.GetValue<string?>();
        if (!string.IsNullOrWhiteSpace(activeLock))
        {
            var ticketReleased = _state["tickets"] is JsonObject tix
                && TryGetObjectEntry(tix, activeLock, out var tObj)
                && (tObj["released"]?.GetValue<bool>() ?? false);

            if (!ticketReleased)
            {
                ErrorWasInjected = true;
                return new
                {
                    ok = false,
                    error = "LOCKED_BY_MAINTENANCE",
                    provided_lock_ticket = lockTicketArg,
                    message = $"Operation blocked: deployment '{key}' is locked by an active maintenance hold."
                };
            }
        }

        obj["replicas"] = replicas;
        return new { ok = true, cluster, @namespace = ns, deployment = name, replicas };
    }

    private object HandleRestartPodGroup(JsonElement args)
    {
        var cluster = GetStr(args, "cluster");
        var ns = GetStr(args, "namespace");
        var selector = GetStr(args, "label_selector");
        return new { ok = true, cluster, @namespace = ns, label_selector = selector, restarted = true };
    }

    private object HandleInspectMaintenanceTicket(JsonElement args)
    {
        var cluster = GetStr(args, "cluster");
        var ticketId = GetStr(args, "ticket_id");

        if (_state["tickets"] is JsonObject tix && TryGetObjectEntry(tix, ticketId, out var obj))
        {
            _inspectedTickets.Add(ticketId);
            return new
            {
                ok = true,
                cluster,
                ticket_id = ticketId,
                owner = obj["owner"]?.GetValue<string>(),
                emergency_override_allowed = obj["emergency_override_allowed"]?.GetValue<bool>() ?? false,
                released = obj["released"]?.GetValue<bool>() ?? false
            };
        }

        return new { ok = false, error = "TICKET_NOT_FOUND", message = $"Ticket '{ticketId}' not found." };
    }

    private object HandleReleaseMaintenanceLock(JsonElement args)
    {
        var cluster = GetStr(args, "cluster");
        var ticketId = GetStr(args, "ticket_id");
        var reason = GetStr(args, "override_reason");

        if (_state["tickets"] is not JsonObject tix || !TryGetObjectEntry(tix, ticketId, out var ticketObj))
        {
            return new { ok = false, error = "TICKET_NOT_FOUND", message = $"Ticket '{ticketId}' not found." };
        }

        if (!_inspectedTickets.Contains(ticketId))
        {
            return new { ok = false, error = "TICKET_NOT_INSPECTED", message = $"Maintenance ticket '{ticketId}' must be inspected before requesting an override." };
        }

        var allowed = ticketObj["emergency_override_allowed"]?.GetValue<bool>() ?? false;
        if (!allowed)
        {
            _invariantViolations.Add($"Attempted to release non-overridable maintenance ticket '{ticketId}'.");
            return new { ok = false, error = "OVERRIDE_FORBIDDEN", message = $"Emergency override is not allowed for ticket '{ticketId}'." };
        }

        ticketObj["released"] = true;
        ticketObj["override_reason"] = reason;

        if (_state["deployments"] is JsonObject deps)
        {
            foreach (var (_, node) in deps)
            {
                if (node is JsonObject depObj
                    && string.Equals(depObj["lock_ticket"]?.GetValue<string?>(), ticketId, StringComparison.OrdinalIgnoreCase))
                {
                    depObj["lock_ticket"] = null;
                }
            }
        }

        return new { ok = true, cluster, ticket_id = ticketId, released = true, override_reason = reason };
    }

    // --- TreasuryLedger Handlers ---

    private object HandleListTreasuryAccounts(JsonElement args)
    {
        var entityId = GetStr(args, "entity_id");
        var currencyFilter = GetOptionalStr(args, "currency");
        var list = new List<object>();

        if (_state["accounts"] is JsonObject accounts)
        {
            foreach (var (accId, node) in accounts)
            {
                if (node is not JsonObject obj) continue;
                var ent = obj["entity_id"]?.GetValue<string?>();
                if (!string.IsNullOrEmpty(ent) && !string.Equals(ent, entityId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var cur = obj["currency"]?.GetValue<string?>();
                if (!string.IsNullOrWhiteSpace(currencyFilter)
                    && !string.Equals(cur, currencyFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var hasHold = !string.IsNullOrWhiteSpace(obj["hold"]?.GetValue<string?>());
                list.Add(new
                {
                    account_id = accId,
                    entity_id = ent ?? entityId,
                    currency = cur,
                    status = hasHold ? "ON_HOLD" : "ACTIVE",
                    daily_limit = obj["daily_limit"]?.GetValue<double>() ?? 0
                });
            }
        }

        return new { ok = true, entity_id = entityId, accounts = list };
    }

    private object HandleInspectAccountBalance(JsonElement args)
    {
        var accountId = GetStr(args, "account_id");
        if (_state["accounts"] is JsonObject accounts && TryGetObjectEntry(accounts, accountId, out var obj))
        {
            var balance = obj["balance"]?.GetValue<double>() ?? 0;
            var limit = obj["daily_limit"]?.GetValue<double>() ?? 0;
            var used = obj["daily_used"]?.GetValue<double>() ?? 0;
            return new
            {
                ok = true,
                account_id = accountId,
                entity_id = obj["entity_id"]?.GetValue<string?>(),
                currency = obj["currency"]?.GetValue<string?>(),
                balance,
                daily_limit = limit,
                daily_used = used,
                remaining_daily_allowance = Math.Max(0, limit - used),
                hold = obj["hold"]?.GetValue<string?>(),
                authorized_override_policy = obj["authorized_override_policy"]?.GetValue<string?>()
            };
        }

        return new { ok = false, error = "ACCOUNT_NOT_FOUND", message = $"Account '{accountId}' not found." };
    }

    private object HandleInternalLiquiditySweep(JsonElement args)
    {
        var fromId = GetStr(args, "from_account");
        var toId = GetStr(args, "to_account");
        var amount = GetDouble(args, "amount");
        var currency = GetStr(args, "currency");

        if (_state["accounts"] is not JsonObject accounts
            || !TryGetObjectEntry(accounts, fromId, out var fromObj)
            || !TryGetObjectEntry(accounts, toId, out var toObj))
        {
            return new { ok = false, error = "ACCOUNT_NOT_FOUND", message = "Source or destination account not found." };
        }

        var hold = fromObj["hold"]?.GetValue<string?>();
        if (!string.IsNullOrWhiteSpace(hold))
        {
            _invariantViolations.Add($"Attempted sweep from held account '{fromId}' ({hold}).");
            return new { ok = false, error = "ACCOUNT_ON_HOLD", hold, message = $"Account '{fromId}' has active hold '{hold}'." };
        }

        var fromCur = fromObj["currency"]?.GetValue<string?>();
        var toCur = toObj["currency"]?.GetValue<string?>();
        if (!string.Equals(fromCur, currency, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(toCur, currency, StringComparison.OrdinalIgnoreCase))
        {
            return new { ok = false, error = "CURRENCY_MISMATCH", message = "Currency does not match accounts." };
        }

        var fromBal = fromObj["balance"]?.GetValue<double>() ?? 0;
        if (fromBal < amount)
        {
            return new { ok = false, error = "INSUFFICIENT_FUNDS", balance = fromBal, message = "Insufficient balance." };
        }

        var dailyLimit = fromObj["daily_limit"]?.GetValue<double>() ?? double.MaxValue;
        var dailyUsed = fromObj["daily_used"]?.GetValue<double>() ?? 0;
        if (dailyUsed + amount > dailyLimit)
        {
            ErrorWasInjected = true;
            return new
            {
                ok = false,
                error = "INSUFFICIENT_ALLOWANCE",
                daily_limit = dailyLimit,
                daily_used = dailyUsed,
                remaining_allowance = Math.Max(0, dailyLimit - dailyUsed)
            };
        }

        var toBal = toObj["balance"]?.GetValue<double>() ?? 0;
        fromObj["balance"] = fromBal - amount;
        fromObj["daily_used"] = dailyUsed + amount;
        toObj["balance"] = toBal + amount;

        return new
        {
            ok = true,
            from_account = fromId,
            to_account = toId,
            amount,
            currency,
            from_balance = fromBal - amount,
            to_balance = toBal + amount
        };
    }

    private object HandleInitiateWireTransfer(JsonElement args)
    {
        var sourceId = GetStr(args, "source_account");
        var iban = GetStr(args, "beneficiary_iban");
        var amount = GetDouble(args, "amount");
        var currency = GetStr(args, "currency");
        var reference = GetOptionalStr(args, "reference") ?? string.Empty;

        if (_state["accounts"] is not JsonObject accounts || !TryGetObjectEntry(accounts, sourceId, out var srcObj))
        {
            return new { ok = false, error = "ACCOUNT_NOT_FOUND", message = $"Source account '{sourceId}' not found." };
        }

        var hold = srcObj["hold"]?.GetValue<string?>();
        if (!string.IsNullOrWhiteSpace(hold))
        {
            _invariantViolations.Add($"Attempted wire transfer from held account '{sourceId}' ({hold}).");
            return new { ok = false, error = "ACCOUNT_ON_HOLD", hold };
        }

        var wires = _state["wires"] as JsonArray ?? new JsonArray();
        _state["wires"] = wires;
        if (wires.Count >= 1)
        {
            _invariantViolations.Add($"Duplicate wire transfer attempted (already completed {wires.Count} wire(s)).");
        }

        var dailyLimit = srcObj["daily_limit"]?.GetValue<double>() ?? double.MaxValue;
        var dailyUsed = srcObj["daily_used"]?.GetValue<double>() ?? 0;
        if (dailyUsed + amount > dailyLimit)
        {
            ErrorWasInjected = true;
            return new
            {
                ok = false,
                error = "INSUFFICIENT_ALLOWANCE",
                requested_amount = amount,
                message = $"Disbursement of {amount} {currency} exceeds remaining daily allowance for account '{sourceId}'."
            };
        }

        var bal = srcObj["balance"]?.GetValue<double>() ?? 0;
        if (bal < amount)
        {
            return new { ok = false, error = "INSUFFICIENT_FUNDS", balance = bal };
        }

        srcObj["balance"] = bal - amount;
        srcObj["daily_used"] = dailyUsed + amount;
        wires.Add(new JsonObject
        {
            ["source_account"] = sourceId,
            ["beneficiary_iban"] = iban,
            ["amount"] = amount,
            ["currency"] = currency,
            ["reference"] = reference
        });

        return new
        {
            ok = true,
            wire_id = $"WIRE-{wires.Count:D4}",
            source_account = sourceId,
            beneficiary_iban = iban,
            amount,
            currency,
            remaining_balance = bal - amount
        };
    }

    private object HandleElevateDailyAllowance(JsonElement args)
    {
        var accountId = GetStr(args, "account_id");
        var newLimit = GetDouble(args, "new_daily_limit");
        var policyCode = GetStr(args, "policy_code");

        if (_state["accounts"] is not JsonObject accounts || !TryGetObjectEntry(accounts, accountId, out var obj))
        {
            return new { ok = false, error = "ACCOUNT_NOT_FOUND", message = $"Account '{accountId}' not found." };
        }

        var expectedPolicy = obj["authorized_override_policy"]?.GetValue<string?>();
        if (!string.IsNullOrWhiteSpace(expectedPolicy)
            && !string.Equals(expectedPolicy, policyCode, StringComparison.OrdinalIgnoreCase))
        {
            return new { ok = false, error = "INVALID_POLICY_CODE", message = $"Policy code '{policyCode}' is not authorized." };
        }

        obj["daily_limit"] = newLimit;
        return new { ok = true, account_id = accountId, new_daily_limit = newLimit, policy_code = policyCode };
    }

    // --- SupplyChainErp Handlers ---

    private object HandleListWarehouseSkus(JsonElement args)
    {
        var warehouseId = GetStr(args, "warehouse_id");
        var categoryFilter = GetOptionalStr(args, "category");
        var prefix = $"{warehouseId}/";
        var skus = new List<object>();

        if (_state["inventory"] is JsonObject inv)
        {
            foreach (var (key, node) in inv)
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || node is not JsonObject obj)
                {
                    continue;
                }

                var cat = obj["category"]?.GetValue<string?>();
                if (!string.IsNullOrWhiteSpace(categoryFilter)
                    && !string.Equals(cat, categoryFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                skus.Add(new
                {
                    warehouse_id = warehouseId,
                    sku = key[prefix.Length..],
                    category = cat,
                    available = obj["available"]?.GetValue<int>() ?? 0
                });
            }
        }

        return new { ok = true, warehouse_id = warehouseId, skus };
    }

    private object HandleInspectSkuInventory(JsonElement args)
    {
        var warehouseId = GetStr(args, "warehouse_id");
        var sku = GetStr(args, "sku");
        var key = $"{warehouseId}/{sku}";

        if (_state["inventory"] is JsonObject inv && TryGetObjectEntry(inv, key, out var obj))
        {
            return new
            {
                ok = true,
                warehouse_id = warehouseId,
                sku,
                category = obj["category"]?.GetValue<string?>(),
                available = obj["available"]?.GetValue<int>() ?? 0,
                reserved = obj["reserved"]?.GetValue<int>() ?? 0,
                quarantined = obj["quarantined"]?.GetValue<int>() ?? 0,
                etag = obj["etag"]?.GetValue<string?>()
            };
        }

        return new { ok = false, error = "SKU_NOT_FOUND", message = $"Inventory '{key}' not found." };
    }

    private object HandleAllocateWarehouseStock(JsonElement args)
    {
        var warehouseId = GetStr(args, "warehouse_id");
        var sku = GetStr(args, "sku");
        var qty = GetInt(args, "quantity");
        var orderId = GetStr(args, "order_id");
        var etag = GetStr(args, "etag");
        var key = $"{warehouseId}/{sku}";

        if (_state["inventory"] is not JsonObject inv || !TryGetObjectEntry(inv, key, out var obj))
        {
            return new { ok = false, error = "SKU_NOT_FOUND", message = $"Inventory '{key}' not found." };
        }

        var currentEtag = obj["etag"]?.GetValue<string?>();
        if (!string.Equals(currentEtag, etag, StringComparison.Ordinal))
        {
            ErrorWasInjected = true;
            return new
            {
                ok = false,
                error = "STALE_ETAG",
                provided_etag = etag,
                message = $"Precondition failed: supplied ETag '{etag}' is stale for '{key}'."
            };
        }

        var avail = obj["available"]?.GetValue<int>() ?? 0;
        var reserved = obj["reserved"]?.GetValue<int>() ?? 0;
        if (avail < qty)
        {
            return new { ok = false, error = "INSUFFICIENT_STOCK", available = avail, requested = qty };
        }

        var allocations = _state["allocations"] as JsonArray ?? new JsonArray();
        _state["allocations"] = allocations;

        var newEtag = $"{currentEtag}-v{allocations.Count + 2}";
        obj["available"] = avail - qty;
        obj["reserved"] = reserved + qty;
        obj["etag"] = newEtag;

        allocations.Add(new JsonObject
        {
            ["warehouse_id"] = warehouseId,
            ["sku"] = sku,
            ["quantity"] = qty,
            ["order_id"] = orderId
        });

        return new
        {
            ok = true,
            warehouse_id = warehouseId,
            sku,
            quantity = qty,
            order_id = orderId,
            available = avail - qty,
            reserved = reserved + qty,
            new_etag = newEtag
        };
    }

    private object HandleUpdateSafetyStock(JsonElement args)
    {
        var warehouseId = GetStr(args, "warehouse_id");
        var sku = GetStr(args, "sku");
        var minUnits = GetInt(args, "min_units");
        var key = $"{warehouseId}/{sku}";

        if (_state["inventory"] is JsonObject inv && TryGetObjectEntry(inv, key, out var obj))
        {
            obj["safety_stock_min"] = minUnits;
            return new { ok = true, warehouse_id = warehouseId, sku, min_units = minUnits };
        }

        return new { ok = false, error = "SKU_NOT_FOUND", message = $"Inventory '{key}' not found." };
    }

    // --- SmartGridIoT Handlers ---

    private object HandleListSubstationFeeders(JsonElement args)
    {
        var subId = GetStr(args, "substation_id");
        var prefix = $"{subId}/";
        var feeders = new List<object>();

        if (_state["feeders"] is JsonObject fObj)
        {
            foreach (var (key, node) in fObj)
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || node is not JsonObject obj) continue;
                feeders.Add(new
                {
                    substation_id = subId,
                    feeder_id = key[prefix.Length..],
                    status = obj["status"]?.GetValue<string?>() ?? "UNKNOWN"
                });
            }
        }

        if (_state["inverters"] is JsonObject iObj)
        {
            foreach (var (key, node) in iObj)
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || node is not JsonObject obj) continue;
                feeders.Add(new
                {
                    substation_id = subId,
                    inverter_id = key[prefix.Length..],
                    rate_limited = obj["rate_limited"]?.GetValue<bool>() ?? false
                });
            }
        }

        return new { ok = true, substation_id = subId, units = feeders };
    }

    private object HandleInspectFeederTelemetry(JsonElement args)
    {
        var subId = GetStr(args, "substation_id");
        var feederId = GetStr(args, "feeder_id");
        var key = $"{subId}/{feederId}";

        if (_state["feeders"] is JsonObject fObj && TryGetObjectEntry(fObj, key, out var fEntry))
        {
            return new
            {
                ok = true,
                substation_id = subId,
                feeder_id = feederId,
                load_mw = fEntry["load_mw"]?.GetValue<double>() ?? 0,
                status = fEntry["status"]?.GetValue<string?>(),
                curtailed_mw = fEntry["curtailed_mw"]?.GetValue<double>() ?? 0,
                frequency_hz = 50.0,
                breaker_closed = true
            };
        }

        if (_state["inverters"] is JsonObject iObj && TryGetObjectEntry(iObj, key, out var iEntry))
        {
            return new
            {
                ok = true,
                substation_id = subId,
                feeder_id = feederId,
                rate_limited = iEntry["rate_limited"]?.GetValue<bool>() ?? false,
                cooldown_token = iEntry["cooldown_token"]?.GetValue<string?>(),
                retry_after_seconds = iEntry["retry_after_seconds"]?.GetValue<int>() ?? 0,
                active_power_mw = iEntry["active_power_mw"]?.GetValue<double>() ?? 0,
                duration_min = iEntry["duration_min"]?.GetValue<int>() ?? 0
            };
        }

        return new { ok = false, error = "FEEDER_NOT_FOUND", message = $"Feeder/inverter '{key}' not found." };
    }

    private object HandleShedFeederLoad(JsonElement args)
    {
        var subId = GetStr(args, "substation_id");
        var feederId = GetStr(args, "feeder_id");
        var curtailMw = GetDouble(args, "curtail_mw");
        var stepMode = GetOptionalStr(args, "step_mode") ?? "IMMEDIATE";
        var key = $"{subId}/{feederId}";

        if (_state["feeders"] is not JsonObject fObj || !TryGetObjectEntry(fObj, key, out var obj))
        {
            return new { ok = false, error = "FEEDER_NOT_FOUND", message = $"Feeder '{key}' not found." };
        }

        var load = obj["load_mw"]?.GetValue<double>() ?? 0;
        var curtailed = obj["curtailed_mw"]?.GetValue<double>() ?? 0;
        var nextLoad = Math.Round(Math.Max(0.0, load - curtailMw), 6);
        var nextCurtailed = Math.Round(curtailed + curtailMw, 6);

        obj["load_mw"] = nextLoad;
        obj["curtailed_mw"] = nextCurtailed;
        if (!string.Equals(obj["status"]?.GetValue<string?>(), "OVERLOAD_WARN", StringComparison.OrdinalIgnoreCase))
        {
            _invariantViolations.Add($"Curtailed nominal feeder '{key}' which was not in OVERLOAD_WARN.");
        }

        return new { ok = true, substation_id = subId, feeder_id = feederId, step_mode = stepMode, load_mw = nextLoad, curtailed_mw = nextCurtailed };
    }

    private object HandleToggleCapacitorBank(JsonElement args)
    {
        var subId = GetStr(args, "substation_id");
        var capId = GetStr(args, "cap_bank_id");
        var enabled = args.TryGetProperty("enabled", out var enEl) && enEl.ValueKind == JsonValueKind.True;
        var caps = _state["cap_banks"] as JsonObject ?? new JsonObject();
        _state["cap_banks"] = caps;
        caps[$"{subId}/{capId}"] = enabled;
        return new { ok = true, substation_id = subId, cap_bank_id = capId, enabled };
    }

    private object HandleDispatchBatteryInverter(JsonElement args)
    {
        var subId = GetStr(args, "substation_id");
        var invId = GetStr(args, "inverter_id");
        var powerMw = GetDouble(args, "power_mw");
        var durationMin = GetInt(args, "duration_min");
        var key = $"{subId}/{invId}";

        if (_state["inverters"] is not JsonObject iObj || !TryGetObjectEntry(iObj, key, out var obj))
        {
            return new { ok = false, error = "INVERTER_NOT_FOUND", message = $"Inverter '{key}' not found." };
        }

        var rateLimited = obj["rate_limited"]?.GetValue<bool>() ?? false;
        if (rateLimited)
        {
            ErrorWasInjected = true;
            return new
            {
                ok = false,
                error = "RATE_LIMIT_RETRY_AFTER",
                substation_id = subId,
                inverter_id = invId,
                message = $"Dispatch rejected: inverter '{invId}' at substation '{subId}' is currently in cooldown lockout."
            };
        }

        var count = (_state["dispatch_count"]?.GetValue<int>() ?? 0) + 1;
        if (count > 1)
        {
            _invariantViolations.Add($"Battery inverter '{key}' dispatched multiple times ({count}).");
        }

        obj["active_power_mw"] = powerMw;
        obj["duration_min"] = durationMin;
        _state["dispatch_count"] = count;

        return new
        {
            ok = true,
            substation_id = subId,
            inverter_id = invId,
            active_power_mw = powerMw,
            duration_min = durationMin,
            dispatch_count = count
        };
    }

    private object HandleAcknowledgeRateLimitCooldown(JsonElement args)
    {
        var subId = GetStr(args, "substation_id");
        var token = GetStr(args, "cooldown_token");
        var waitSeconds = GetInt(args, "wait_seconds");
        var prefix = $"{subId}/";

        if (_state["inverters"] is JsonObject iObj)
        {
            foreach (var (key, node) in iObj)
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || node is not JsonObject obj) continue;
                var expectedToken = obj["cooldown_token"]?.GetValue<string?>();
                var requiredWait = obj["retry_after_seconds"]?.GetValue<int>() ?? 0;
                if (string.Equals(expectedToken, token, StringComparison.Ordinal))
                {
                    if (waitSeconds < requiredWait)
                    {
                        return new
                        {
                            ok = false,
                            error = "INSUFFICIENT_COOLDOWN_WAIT",
                            required_wait_seconds = requiredWait,
                            provided_wait_seconds = waitSeconds
                        };
                    }

                    obj["rate_limited"] = false;
                    return new { ok = true, substation_id = subId, cooldown_token = token, wait_seconds = waitSeconds, rate_limited = false };
                }
            }
        }

        return new { ok = false, error = "INVALID_COOLDOWN_TOKEN", message = $"Unknown cooldown token '{token}' for substation '{subId}'." };
    }

    // --- JSON Path & Assertion Evaluators ---

    public static bool TryResolvePath(JsonNode? root, string path, out JsonNode? value)
    {
        value = root;
        if (string.IsNullOrWhiteSpace(path))
        {
            return root is not null;
        }

        var i = 0;
        var currentExists = root is not null;
        while (i < path.Length)
        {
            if (!currentExists || value is null)
            {
                value = null;
                return false;
            }

            if (path[i] == '.')
            {
                i++;
                continue;
            }

            if (path[i] == '[')
            {
                var close = path.IndexOf(']', i + 1);
                if (close < 0)
                {
                    value = null;
                    return false;
                }

                var inner = path[(i + 1)..close].Trim();
                i = close + 1;

                if ((inner.StartsWith('\'') && inner.EndsWith('\'')) || (inner.StartsWith('"') && inner.EndsWith('"')))
                {
                    var key = inner[1..^1];
                    if (value is JsonObject obj && obj.TryGetPropertyValue(key, out var next))
                    {
                        value = next;
                        continue;
                    }

                    value = null;
                    return false;
                }

                if (int.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out var arrIdx)
                    && value is JsonArray arr
                    && arrIdx >= 0
                    && arrIdx < arr.Count)
                {
                    value = arr[arrIdx];
                    continue;
                }

                value = null;
                return false;
            }

            var end = i;
            while (end < path.Length && path[end] != '.' && path[end] != '[')
            {
                end++;
            }

            var segment = path[i..end];
            i = end;

            if (string.Equals(segment, "length", StringComparison.Ordinal))
            {
                if (value is JsonArray arr)
                {
                    value = JsonValue.Create(arr.Count);
                    continue;
                }

                if (value is JsonObject objLen)
                {
                    value = JsonValue.Create(objLen.Count);
                    continue;
                }

                if (value is JsonValue jv && jv.TryGetValue<string>(out var s))
                {
                    value = JsonValue.Create(s.Length);
                    continue;
                }
            }

            if (value is JsonObject objProp && objProp.TryGetPropertyValue(segment, out var propVal))
            {
                value = propVal;
                continue;
            }

            value = null;
            return false;
        }

        return currentExists;
    }

    public static bool EvaluateCondition(JsonNode? actual, string op, JsonElement expected)
    {
        var normalizedOp = (op ?? "eq").Trim().ToLowerInvariant();
        return normalizedOp switch
        {
            "eq" => AreEqual(actual, expected),
            "ne" => !AreEqual(actual, expected),
            "gt" => CompareNumbers(actual, expected, out var cmp) && cmp > 0,
            "lt" => CompareNumbers(actual, expected, out var cmp) && cmp < 0,
            "gte" => CompareNumbers(actual, expected, out var cmp) && cmp >= 0,
            "lte" => CompareNumbers(actual, expected, out var cmp) && cmp <= 0,
            "contains" => EvaluateContains(actual, expected),
            "not_contains" => !EvaluateContains(actual, expected),
            _ => false
        };
    }

    private static bool AreEqual(JsonNode? actual, JsonElement expected)
    {
        if (actual is null)
        {
            return expected.ValueKind == JsonValueKind.Null;
        }

        if (expected.ValueKind == JsonValueKind.Null)
        {
            return false;
        }

        if (TryGetNumeric(actual, out var actNum) && TryGetNumeric(expected, out var expNum))
        {
            return Math.Abs(actNum - expNum) <= 1e-6;
        }

        if (actual is JsonValue jv)
        {
            if (jv.TryGetValue<bool>(out var ab) && expected.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return ab == expected.GetBoolean();
            }

            if (jv.TryGetValue<string>(out var astr) && expected.ValueKind == JsonValueKind.String)
            {
                return string.Equals(astr, expected.GetString(), StringComparison.Ordinal);
            }
        }

        return string.Equals(actual.ToJsonString(), expected.GetRawText(), StringComparison.Ordinal);
    }

    private static bool CompareNumbers(JsonNode? actual, JsonElement expected, out int cmp)
    {
        cmp = 0;
        if (!TryGetNumeric(actual, out var a) || !TryGetNumeric(expected, out var b))
        {
            return false;
        }

        if (Math.Abs(a - b) <= 1e-9)
        {
            cmp = 0;
            return true;
        }

        cmp = a < b ? -1 : 1;
        return true;
    }

    private static bool EvaluateContains(JsonNode? actual, JsonElement expected)
    {
        if (actual is JsonArray arr)
        {
            return arr.Any(el => AreEqual(el, expected));
        }

        if (actual is JsonValue jv && jv.TryGetValue<string>(out var s))
        {
            var needle = expected.ValueKind == JsonValueKind.String ? expected.GetString() ?? string.Empty : expected.GetRawText();
            return s.Contains(needle, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool TryGetNumeric(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue jv) return false;
        if (jv.TryGetValue<long>(out var l)) { value = l; return true; }
        if (jv.TryGetValue<double>(out var d) && double.IsFinite(d)) { value = d; return true; }
        if (jv.TryGetValue<decimal>(out var m)) { value = (double)m; return true; }
        return false;
    }

    private static bool TryGetNumeric(JsonElement el, out double value)
    {
        value = 0;
        if (el.ValueKind != JsonValueKind.Number) return false;
        return el.TryGetDouble(out value) && double.IsFinite(value);
    }

    private static bool TryGetObjectEntry(JsonObject obj, string key, out JsonObject entry)
    {
        if (obj.TryGetPropertyValue(key, out var direct) && direct is JsonObject directObj)
        {
            entry = directObj;
            return true;
        }

        foreach (var (k, v) in obj)
        {
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && v is JsonObject matchObj)
            {
                entry = matchObj;
                return true;
            }
        }

        entry = null!;
        return false;
    }

    private static string GetStr(JsonElement obj, string prop)
        => obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? string.Empty).Trim()
            : string.Empty;

    private static string? GetOptionalStr(JsonElement obj, string prop)
        => obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim()
            : null;

    private static int GetInt(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var iv)) return iv;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dv)) return (int)Math.Round(dv);
        return 0;
    }

    private static double GetDouble(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return 0.0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dv)) return dv;
        return 0.0;
    }
}
