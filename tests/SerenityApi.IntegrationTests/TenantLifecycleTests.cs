using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Serenity.Data;
using SerenityApi.Multitenancy;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using Xunit;
using static SerenityApi.IntegrationTests.AuthenticationProofTests;
using static SerenityApi.IntegrationTests.TenantAclTests;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed partial class TenantLifecycleTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BackupRestoreRetireAndDecommissionKeepTenantGrantsAndCatalogsIsolated()
    {
        var metrics = new ConcurrentBag<(string Name, string Tags)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, owner) =>
            {
                if (instrument.Meter.Name == TenantLifecycle.MeterName)
                    owner.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            metrics.Add((instrument.Name, string.Join(",", tags.ToArray().Select(tag => $"{tag.Key}={tag.Value}")))));
        listener.Start();

        await using var fixture = new TenantWarehouseFixture();
        await fixture.InitializeAsync();
        var (a, b) = (fixture.Pair.Tenants[0], fixture.Pair.Tenants[1]);
        var reader = await CreateUser(fixture, "lifecycle-reader", allowRead: false);
        await using var control = await fixture.OpenControlAsync(Cancellation);
        fixture.Settings["ConnectionStrings:TenantRegistryOperator"] = fixture.ConnectionString;
        fixture.Settings["ConnectionStrings:TenantRestoreOperator"] = fixture.ConnectionString;
        fixture.Settings["ConnectionStrings:TenantRestoreVerifier"] = fixture.ConnectionString;
        fixture.Settings["ConnectionStrings:TenantDecommissionOperator"] = fixture.ConnectionString;
        fixture.Settings["ConnectionStrings:TenantDecommissionApprover"] = fixture.ConnectionString;
        var id = Guid.NewGuid();
        const string clientId = "sapi-dotnet-probe";
        const string callback = "http://127.0.0.1:4174/callback";
        foreach (var tenant in fixture.Pair.Tenants)
        {
            AddMembership(control, tenant.TenantId, reader.Id);
            GrantDirect(control, tenant.TenantId, reader.Id, "Warehouse:Read");
            SqlMapper.Execute(control, """
                INSERT platform.TenantClients (TenantId, ClientId) VALUES (@TenantId, @clientId)
                """, new { tenant.TenantId, clientId });
            await fixture.SeedAsync(tenant, id, "SAME", $"Catalog {tenant.Marker}", null, Cancellation);
        }

        using var http = fixture.CreateClient();
        var tokensA = await TokensAsync(a);
        var tokensB = await TokensAsync(b);
        var workA = WorkFor(a);
        var workB = WorkFor(b);
        await AssertWarehouse(tokensA.Access, HttpStatusCode.OK, "Catalog 1");
        await AssertWarehouse(tokensB.Access, HttpStatusCode.OK, "Catalog 2");

        await using var master = new SqlConnection(new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
        await master.OpenAsync(Cancellation);
        var dataPath = SqlMapper.Query<string>(master, "SELECT CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultDataPath'))").Single();
        var backup = Path.Join(dataPath, $"{a.Catalog}.bak");
        Assert.StartsWith("SapiTenantA_", a.Catalog);
        Assert.False(File.Exists(backup));
        try
        {
            await SqlAsync($"BACKUP DATABASE [{a.Catalog}] TO DISK = @backup WITH COPY_ONLY, CHECKSUM");
            await SqlAsync("RESTORE VERIFYONLY FROM DISK = @backup WITH CHECKSUM");

            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = RunWorkAsync(workA, async () =>
            {
                entered.SetResult();
                await release.Task.WaitAsync(Cancellation);
            });
            var suspendOperation = Guid.NewGuid();
            Task<(int Exit, string Output, string Error)>? suspending = null;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
                suspending = InvokeAsync("suspend", a, suspendOperation);
                await WaitForRegistryLockAsync(control, a.OrganizationId);
                Assert.False(suspending.IsCompleted);
            }
            finally
            {
                release.TrySetResult();
            }
            Assert.Equal("Catalog 1", await running);
            var suspend = await suspending!;
            Assert.Equal(("SUSPENDED", 2L, true), ReadReceipt(suspend));
            await AssertBlockedWorkAsync(workA);
            Assert.Equal("Catalog 2", await RunWorkAsync(workB));
            await AssertWarehouse(tokensA.Access, HttpStatusCode.Unauthorized);
            await AssertWarehouse(tokensB.Access, HttpStatusCode.OK, "Catalog 2");
            using (var deniedRefresh = await RefreshAsync(tokensA.Refresh))
                Assert.Equal(HttpStatusCode.BadRequest, deniedRefresh.StatusCode);
            using (var allowedRefresh = await RefreshAsync(tokensB.Refresh))
                Assert.Equal(HttpStatusCode.OK, allowedRefresh.StatusCode);
            SqlMapper.Execute(control, """
                DELETE platform.TenantUserPermissions WHERE TenantId = @TenantId AND UserId = @Id AND PermissionKey = 'Warehouse:Read'
                """, new { a.TenantId, reader.Id });

            var restoreId = Guid.NewGuid();
            var change = Guid.NewGuid();
            var inspection = await InvokeAsync("inspect", a, Guid.NewGuid());
            Assert.Equal(0, inspection.Exit);
            Assert.DoesNotContain(a.Catalog, inspection.Output, StringComparison.OrdinalIgnoreCase);
            using (var catalogReceipt = JsonDocument.Parse(inspection.Output))
                Assert.Equal(TenantMigrations.WarehouseAuditVersion, catalogReceipt.RootElement.GetProperty("SchemaVersion").GetInt64());
            fixture.Settings[$"MultiTenancy:Databases:{a.ConnectionKey}"] = fixture.Pair.For(b);
            var swapped = await InvokeAsync("restore", a, restoreId, change);
            Assert.Equal((1, "TenantDatabaseIdentityMismatch"), (swapped.Exit, swapped.Error));
            fixture.Settings[$"MultiTenancy:Databases:{a.ConnectionKey}"] = fixture.Pair.For(a);
            await using (var db = await fixture.OpenTenantAsync(a, Cancellation))
            {
                SqlMapper.Execute(db, """
                    ALTER TABLE dbo.WarehouseMutationAudit NOCHECK CONSTRAINT FK_WarehouseMutationAudit_Tenant;
                    UPDATE dbo.Warehouses SET Name = 'After backup';
                    """);
                SqlConnection.ClearPool(db);
            }
            var drift = await InvokeAsync("restore", a, restoreId, change);
            Assert.Equal((1, "TenantDatabaseSchemaUnverified"), (drift.Exit, drift.Error));
            Assert.Equal("SUSPENDED", State(a));

            // Restore only the scratch tenant database created by this fixture.
            await SqlAsync($"ALTER DATABASE [{a.Catalog}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE");
            try
            {
                await SqlAsync($"RESTORE DATABASE [{a.Catalog}] FROM DISK = @backup WITH REPLACE, RECOVERY, CHECKSUM");
            }
            finally
            {
                await SqlAsync($"ALTER DATABASE [{a.Catalog}] SET MULTI_USER");
            }
            await SqlAsync($"DBCC CHECKDB (N'{a.Catalog}') WITH NO_INFOMSGS, ALL_ERRORMSGS");
            var restored = await InvokeAsync("restore", a, restoreId, change);
            Assert.Equal(("ACTIVE", 3L, true), ReadReceipt(restored));
            await AssertBlockedWorkAsync(workA);
            Assert.Equal("Catalog 1", await RunWorkAsync(WorkFor(a)));
            Assert.Equal(restored, await InvokeAsync("restore", a, restoreId, change));
            Assert.Equal(1, SqlMapper.Query<int>(control, """
                SELECT COUNT(*) FROM platform.TenantRegistryAudit
                WHERE TenantId = @TenantId AND OperationId = @restoreId AND ActorLogin = ORIGINAL_LOGIN()
                """, new { a.TenantId, restoreId }).Single());
            await AssertWarehouse(tokensA.Access, HttpStatusCode.Unauthorized);
            await AssertWarehouse((await TokensAsync(a)).Access, HttpStatusCode.Forbidden);
            GrantDirect(control, a.TenantId, reader.Id, "Warehouse:Read");
            var freshA = await TokensAsync(a);
            await AssertWarehouse(freshA.Access, HttpStatusCode.OK, "Catalog 1");
            await AssertWarehouse(tokensB.Access, HttpStatusCode.OK, "Catalog 2");

            var retireId = Guid.NewGuid();
            var freshWork = WorkFor(a);
            var retire = await InvokeAsync("retire", a, retireId);
            Assert.Equal(("RETIRED", 4L, true), ReadReceipt(retire));
            await AssertBlockedWorkAsync(freshWork);
            await AssertWarehouse(freshA.Access, HttpStatusCode.Unauthorized);
            Assert.Equal(1, (await InvokeAsync("restore", a, Guid.NewGuid(), change)).Exit);
            Assert.Equal(2, (await InvokeAsync("decommission", a, Guid.NewGuid())).Exit);
            Assert.Equal(1, (await InvokeAsync("decommission", b, Guid.NewGuid(), change)).Exit);
            var decommissionId = Guid.NewGuid();
            var missingApproval = await InvokeAsync("decommission", a, decommissionId, change);
            Assert.Equal((1, "RegistryApprovalRequired"), (missingApproval.Exit, missingApproval.Error));
            var approvalId = Guid.NewGuid();
            var approved = await InvokeAsync("approve-decommission", a, approvalId, change);
            Assert.Equal(("RETIRED", 4L, false), ReadReceipt(approved));
            Assert.Equal(approved, await InvokeAsync("approve-decommission", a, approvalId, change));
            var decommission = await InvokeAsync("decommission", a, decommissionId, change);
            Assert.Equal(("DECOMMISSIONED", 5L, true), ReadReceipt(decommission));
            await AssertBlockedWorkAsync(WorkFor(a));
            Assert.Equal("Catalog 2", await RunWorkAsync(workB));
            Assert.Equal(decommission, await InvokeAsync("decommission", a, decommissionId, change));
            Assert.Equal(1, (await InvokeAsync("decommission", a, decommissionId, Guid.NewGuid())).Exit);
            Assert.Equal(retire, await InvokeAsync("retire", a, retireId));
            Assert.Equal(1, SqlMapper.Query<int>(control, """
                SELECT COUNT(*) FROM platform.TenantRegistryAudit
                WHERE TenantId = @TenantId AND OperationId = @decommissionId AND ChangeId = @change
                    AND ActorLogin = ORIGINAL_LOGIN()
                """, new { a.TenantId, decommissionId, change }).Single());
            await using var retained = await fixture.OpenTenantAsync(a, Cancellation);
            Assert.Equal("Catalog 1", SqlMapper.Query<string>(retained, "SELECT Name FROM dbo.Warehouses WHERE WarehouseId = @id", new { id }).Single());
            await AssertWarehouse(tokensB.Access, HttpStatusCode.OK, "Catalog 2");
            Assert.Contains(("serenity.tenant.lifecycle.operations", "operation=decommission,outcome=success"), metrics);
            Assert.Contains(("serenity.tenant.catalog.failures", "reason=TenantDatabaseSchemaUnverified"), metrics);
        }
        finally
        {
            // CI runs SQL Server in a container. Its synthetic backup disappears with the container.
            if (File.Exists(backup))
                File.Delete(backup);
        }

        async Task SqlAsync(string sql)
        {
            using var command = new SqlCommand(sql, master);
            command.Parameters.AddWithValue("@backup", backup);
            await command.ExecuteNonQueryAsync(Cancellation);
        }

        string State(TenantTestDatabase tenant) => SqlMapper.Query<string>(control,
            "SELECT State FROM platform.Tenants WHERE TenantId = @TenantId", new { tenant.TenantId }).Single();

        TenantWorkBinding WorkFor(TenantTestDatabase tenant) => SqlMapper.Query<TenantWorkBinding>(control, """
            SELECT t.TenantId, CONVERT(bigint, t.Version) AS TenantRevision, CONVERT(bigint, o.Version) AS OrganizationRevision
            FROM platform.Tenants t JOIN platform.Organizations o ON o.OrganizationId = t.OrganizationId
            WHERE t.TenantId = @TenantId
            """, new { tenant.TenantId }).Single();

        async Task<string> RunWorkAsync(TenantWorkBinding binding, Func<Task>? beforeReturn = null)
        {
            await using var scope = fixture.Host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<TenantWorkerScope>().RunAsync(binding, async (catalog, token) =>
            {
                using var command = new SqlCommand("SELECT Name FROM dbo.Warehouses WHERE WarehouseId = @id", catalog);
                command.Parameters.AddWithValue("@id", id);
                var name = Assert.IsType<string>(await command.ExecuteScalarAsync(token));
                if (beforeReturn is not null)
                    await beforeReturn();
                return name;
            }, Cancellation);
        }

        async Task AssertBlockedWorkAsync(TenantWorkBinding binding)
        {
            var error = await Assert.ThrowsAsync<TenantDatabaseException>(() => RunWorkAsync(binding));
            Assert.Equal("TenantWorkUnavailable", error.Code);
        }

        async Task<(int Exit, string Output, string Error)> InvokeAsync(string command, TenantTestDatabase tenant, Guid operation, Guid? approval = null)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            string[] args = [command, tenant.OrganizationId.ToString("D"), operation.ToString("D"), tenant.TenantId.ToString("D"),
                ..approval is { } changeId ? new[] { changeId.ToString("D") } : Array.Empty<string>()];
            var exit = await TenantRegistryCommand.RunAsync(args, fixture.Settings, output, error, Cancellation);
            return (exit, output.ToString().Trim(), error.ToString().Trim());
        }


        async Task<(string Access, string Refresh)> TokensAsync(TenantTestDatabase tenant)
        {
            using var browser = fixture.CreateClient();
            var request = AuthorizationRequest.Create(clientId: clientId, redirectUri: callback, scope: "warehouse.read offline_access");
            request = request with { Path = QueryHelpers.AddQueryString(request.Path, "tenant", tenant.TenantId.ToString("D")) };
            var code = await GrantCode(browser, reader, request);
            using var response = await ExchangeCode(browser, code, request.Verifier, clientId, callback);
            using var json = await ReadAsync(response);
            return (json.RootElement.GetProperty("access_token").GetString()!, json.RootElement.GetProperty("refresh_token").GetString()!);
        }

        async Task<HttpResponseMessage> RefreshAsync(string refresh)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["refresh_token"] = refresh
            });
            return await http.PostAsync("/connect/token", form, Cancellation);
        }

        async Task AssertWarehouse(string token, HttpStatusCode status, string? marker = null)
        {
            using var response = await SendAsync(http, token, "/api/v1/Warehouse/Retrieve", HttpMethod.Post, new { EntityId = id });
            Assert.Equal(status, response.StatusCode);
            if (marker is null)
                return;
            using var json = await ReadAsync(response);
            Assert.Equal(marker, json.RootElement.GetProperty("Entity").GetProperty("Name").GetString());
        }
    }

    private static async Task WaitForRegistryLockAsync(SqlConnection connection, Guid organization, SqlTransaction? transaction = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var command = new SqlCommand("""
            SELECT APPLOCK_TEST(N'TenantRegistryOperator', UPPER(CONCAT(N'SerenityApi.TenantRegistry:', @OrganizationId)),
                N'Exclusive', N'Session')
            """, connection, transaction);
        command.Parameters.AddWithValue("@OrganizationId", organization);
        while (await command.ExecuteScalarAsync(timeout.Token) is not 0)
            await Task.Delay(TimeSpan.FromMilliseconds(25), timeout.Token);
    }

    private static (string?, long, bool) ReadReceipt((int Exit, string Output, string Error) result)
    {
        Assert.True(result.Exit == 0, result.Error);
        using var json = JsonDocument.Parse(result.Output);
        return (json.RootElement.GetProperty("State").GetString(), json.RootElement.GetProperty("SecurityRevision").GetInt64(),
            json.RootElement.GetProperty("Changed").GetBoolean());
    }
}
