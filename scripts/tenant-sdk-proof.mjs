import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { createHash, randomBytes, randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { mkdtemp, readdir, rm } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { createInterface } from 'node:readline';

const require = createRequire(new URL('../clients/web-probe/package.json', import.meta.url));
const { chromium } = require('playwright-core');
const hostDll = resolve(process.env.SAPI_PROOF_HOST_DLL ?? 'src/SerenityApi.Web/bin/Debug/net10.0/SerenityApi.Web.dll');
const nativeDll = resolve(process.env.SAPI_PROOF_NATIVE_DLL ?? 'clients/dotnet-probe/bin/Debug/net10.0/SerenityApi.DotnetProbe.dll');
const server = process.env.SAPI_PROOF_SQL_SERVER ?? 'localhost';
if (!/^(localhost|127\.0\.0\.1|\(localdb\)\\[A-Za-z0-9_-]+)$/i.test(server))
  throw new Error('Use a local synthetic SQL Server instance.');
const control = 'SapiMt06_' + randomBytes(12).toString('hex');
const scratch = await mkdtemp(join(tmpdir(), 'sapi-mt06-'));
const tenants = ['A', 'B'].map(letter => ({
  letter, id: randomUUID(), organization: randomUUID(), catalog: control + '_' + letter, key: 'mt06-' + letter,
}));
const warehouseId = randomUUID();
const user = 'sapi-mt06';
const password = randomBytes(32).toString('base64url');
const salt = randomBytes(5).toString('hex');
const hash = createHash('sha512').update(password + salt).digest('base64').replace(/=+$/, '');
const probes = ['sapi-web-probe', 'sapi-dotnet-probe'];
const connection = db => `Server=${server};Database=${db};Integrated Security=True;Encrypt=True;TrustServerCertificate=True`;
const hostEnv = {
  ...process.env,
  ASPNETCORE_ENVIRONMENT: 'Development',
  DOTNET_ENVIRONMENT: 'Development',
  Authentication__EnableProofClient: 'true',
  Authentication__EnableManagedHost: 'false',
  MultiTenancy__Enabled: 'true',
  ConnectionStrings__Default__ProviderName: 'Microsoft.Data.SqlClient',
  ConnectionStrings__Default__ConnectionString: connection(control),
  ConnectionStrings__TenantProvisioningOperator: connection(control),
  ConnectionStrings__TenantRegistryOperator: connection(control),
  ConnectionStrings__TenantRestoreOperator: connection(control),
  ConnectionStrings__TenantRestoreVerifier: connection(control),
};
const children = [];
const timeout = 15_000;
let stage = 'initialize SQL Server';
let browser;

function sql(database, statement) {
  const result = spawnSync('sqlcmd', ['-S', server, '-d', database, '-E', '-C', '-I', '-b', '-l', '5', '-X1', '-h', '-1', '-W'],
    { input: statement + '\nGO\n', encoding: 'utf8', windowsHide: true });
  if (result.status !== 0) {
    const number = /\bMsg (\d+)\b/.exec((result.stderr ?? '') + (result.stdout ?? ''))?.[1];
    throw new Error(number ? 'SQL Server error ' + number : 'sqlcmd failed');
  }
  return result.stdout;
}

function hostCommand(...args) {
  const result = spawnSync('dotnet', [hostDll, ...args], { env: hostEnv, encoding: 'utf8', windowsHide: true });
  if (result.status !== 0) {
    const category = /^(Tenant[A-Za-z]+)|\b([A-Za-z]+Exception):/m.exec(result.stderr ?? '');
    throw new Error(category?.[1] ?? category?.[2] ?? 'Host command failed');
  }
  return result.stdout;
}

function start(command, args, env) {
  const child = spawn(command, args, { env, stdio: ['pipe', 'pipe', 'ignore'], windowsHide: true });
  const exited = once(child, 'exit');
  const lines = createInterface(child.stdout)[Symbol.asyncIterator]();
  async function until(predicate) {
    const abort = AbortSignal.timeout(timeout);
    const timedOut = new Promise(resolve => abort.addEventListener('abort', () => resolve({ done: true }), { once: true }));
    const output = [];
    while (!abort.aborted) {
      const event = await Promise.race([lines.next(), timedOut]);
      if (event.done) break;
      output.push(event.value);
      if (predicate(event.value)) return output;
    }
    throw new Error('Expected a process signal');
  }
  const processHandle = {
    until,
    write: value => child.stdin.write(value + '\n'),
    exited,
    async stop() {
      if (child.exitCode === null && child.signalCode === null) child.kill();
      await exited;
    },
  };
  children.push(processHandle);
  return processHandle;
}

function ready(child) {
  return child.until(line => line === 'Ready.');
}

async function command(child, input, expected) {
  child.write(input);
  const output = await ready(child);
  assert(output.some(line => line.includes(expected)));
}

async function authorize(page) {
  await page.getByLabel('Username').fill(user, { timeout });
  await page.getByLabel('Password').fill(password, { timeout });
  await page.getByRole('button', { name: 'Sign in', exact: true }).click({ timeout });
  await page.getByRole('button', { name: 'Allow', exact: true }).click({ timeout });
}

async function nativeSignIn(child, page, tenant) {
  const line = (await child.until(value => value.startsWith('AUTHORIZE '))).at(-1);
  const url = new URL(line.slice('AUTHORIZE '.length));
  assert.equal(url.searchParams.get('tenant'), tenant.id);
  assert.equal(url.searchParams.get('code_challenge_method'), 'S256');
  await page.goto(url.href, { timeout });
  await authorize(page);
  assert((await ready(child)).some(value => value.startsWith('Signed in ') && value.includes(tenant.id)));
}

async function webWarehouse(page, tenant) {
  await page.locator('#warehouse-list button').filter({ hasText: 'Warehouse ' + tenant.letter }).waitFor({ timeout });
  assert.equal(await page.locator('#warehouse-list button').count(), 1);
  assert.deepEqual(await page.evaluate(() => [location.search, sessionStorage.length, localStorage.length]), ['', 0, 0]);
}

try {
  sql('master', `CREATE DATABASE [${control}];`);
  hostCommand('--migrate');
  sql(control, `
    INSERT dbo.Users (Username, NormalizedUsername, DisplayName, Source, PasswordHash, PasswordSalt, InsertDate, InsertUserId, IsActive)
    VALUES ('${user}', '${user.toUpperCase()}', 'MT06 Synthetic', 'site', '${hash}', '${salt}', SYSUTCDATETIME(), 1, 1);
    UPDATE auth.OpenIddictApplications
    SET Permissions = JSON_MODIFY(Permissions, 'append $', 'scp:administration.read')
    WHERE ClientId IN ('${probes.join("','")}');
  `);
  const actorId = Number(sql(control, `SET NOCOUNT ON; SELECT UserId FROM dbo.Users WHERE Username = '${user}';`).trim());
  assert(Number.isInteger(actorId) && actorId > 0);
  for (const tenant of tenants) {
    stage = 'provision SQL catalog ' + tenant.letter;
    sql(control, `
      INSERT platform.Organizations (OrganizationId, Code, DisplayName) VALUES ('${tenant.organization}', '${tenant.key}', '${tenant.key}');
      INSERT platform.Tenants (TenantId, OrganizationId, Code, DisplayName, State)
      VALUES ('${tenant.id}', '${tenant.organization}', 'store', '${tenant.key}', 'PENDING');
    `);
    hostEnv['MultiTenancy__Databases__' + tenant.key] = connection(tenant.catalog);
    hostEnv['MultiTenancy__ProvisioningDatabases__' + tenant.key] = connection(tenant.catalog);
    hostEnv['MultiTenancy__Provisioning__' + tenant.id + '__Key'] = tenant.key;
    hostEnv['MultiTenancy__Provisioning__' + tenant.id + '__CreateCatalog'] = 'true';
    const operation = randomUUID();
    const provision = ['--tenant-provision', tenant.organization, tenant.id, operation];
    const receipt = JSON.parse(hostCommand(...provision));
    assert.equal(receipt.TenantId, tenant.id);
    assert.equal(receipt.Phase, 'COMPLETED');
    const replay = JSON.parse(hostCommand(...provision));
    assert.equal(replay.OperationId, operation);
    assert.equal(replay.Attempts, receipt.Attempts);
    sql(control, `
      INSERT platform.TenantClients (TenantId, ClientId) VALUES ${probes.map(id => `('${tenant.id}','${id}')`).join(',')};
      INSERT platform.TenantMemberships (TenantId, UserId) SELECT '${tenant.id}', UserId FROM dbo.Users WHERE Username = '${user}';
      INSERT platform.TenantUserPermissions (TenantId, UserId, PermissionKey, Granted)
      SELECT '${tenant.id}', account.UserId, permission.Name, 1 FROM dbo.Users AS account
      CROSS JOIN (VALUES ('Warehouse:Read'), ('Warehouse:Create'), ('Warehouse:Update'),
        ('Warehouse:Delete'), ('TenantAdministration:Manage')) AS permission(Name)
      WHERE account.Username = '${user}';
      INSERT platform.TenantRoles (TenantId, Name) VALUES ('${tenant.id}', 'Role & ${tenant.letter}');
    `);
    sql(tenant.catalog, `
      IF DB_NAME() <> '${tenant.catalog}' OR NOT EXISTS (
        SELECT 1 FROM dbo.TenantDatabaseIdentity WHERE Id = 1 AND TenantId = '${tenant.id}'
      ) THROW 50000, 'Catalog binding differs', 1;
      INSERT dbo.Warehouses (WarehouseId, Code, Name) VALUES ('${warehouseId}', 'MT06', 'Warehouse ${tenant.letter}');
    `);
  }
  console.log('SQL catalog receipts: A and B identity verified, provisioning replay kept both operation IDs and attempt counts.');

  stage = 'start HTTPS host and web probe';
  const host = start('dotnet', [hostDll, '--urls', 'https://127.0.0.1:0'], hostEnv);
  const address = (await host.until(line => line.includes('Now listening on: https://127.0.0.1:'))).at(-1);
  const authority = 'https://localhost:' + /:(\d+)\s*$/.exec(address)[1];
  const publicEnv = { ...process.env, SAPI_PROBE_AUTHORITY: authority };
  const web = start(process.execPath, [resolve('clients/web-probe/server.mjs')], {
    ...publicEnv, SAPI_PROBE_TENANTS: tenants.map(tenant => tenant.id).join(' '),
    SAPI_PROBE_SCOPES: 'warehouse.read warehouse.write administration.read offline_access',
  });
  await web.until(line => line.startsWith('Web probe ready'));
  browser = await chromium.launch({ channel: 'chrome' });
  console.log('Chrome ' + browser.version());
  const webContext = await browser.newContext();
  const page = await webContext.newPage();
  const webUrl = 'http://127.0.0.1:4173';
  const [a, b] = tenants;
  const grant = type => page.waitForResponse(response => response.url() === authority + '/connect/token' &&
    response.request().method() === 'POST' &&
    new URLSearchParams(response.request().postData()).get('grant_type') === type, { timeout });
  const credential = async result => {
    const response = await result;
    assert.equal(response.status(), 200);
    assert(!new URLSearchParams(response.request().postData()).has('tenant'));
    const body = await response.json();
    return { accessToken: body.access_token, refreshToken: body.refresh_token, expiresInSeconds: body.expires_in };
  };

  stage = 'web authorize A and refresh';
  await page.goto(webUrl, { timeout });
  await page.locator('#tenant').selectOption(a.id);
  const exchangeA = grant('authorization_code');
  await page.locator('#warehouse-sign-in').click({ timeout });
  await authorize(page);
  await credential(exchangeA);
  await webWarehouse(page, a);
  const refreshA = grant('refresh_token');
  await page.locator('#workspace-refresh').click({ timeout });
  await page.locator('#session-status[data-code="SessionRefreshed"]').waitFor({ timeout });
  const refreshedA = await credential(refreshA);
  await page.locator('#warehouse-new').click({ timeout });
  await webContext.setOffline(true);
  await page.locator('#warehouse-code').fill('DRAFT-A');
  await page.locator('#warehouse-name').fill('Unsaved A');
  await webContext.setOffline(false);

  stage = 'web switch A to B and verify profile, contract and cache';
  await page.locator('#tenant').selectOption(b.id);
  page.once('dialog', dialog => dialog.accept());
  const exchangeB = grant('authorization_code');
  await page.locator('#switch-tenant').click({ timeout });
  await authorize(page);
  const initialB = await credential(exchangeB);
  await webWarehouse(page, b);
  assert.equal(await page.locator('#warehouse-form').isVisible(), false);
  assert.equal(await page.locator('#warehouse-code').inputValue(), '');
  const sdkReceipt = await page.evaluate(async ({ authority, a, b, warehouseId, initialA, initialB, webUrl }) => {
    const { createClientProfile } = await import('/typescript-sdk/src/client-profile.js');
    const { TenantSession } = await import('/typescript-sdk/src/tenant-session.js');
    const profile = tenant => createClientProfile({ authority, clientId: 'sapi-web-probe',
      redirectUri: webUrl + '/callback', scopes: ['warehouse.read', 'administration.read'], tenantId: tenant.id }, true);
    const noRotation = () => Promise.reject(new Error('Unexpected SDK refresh'));
    const m = await TenantSession.open(profile(a), initialA, noRotation);
    const n = await TenantSession.open(profile(b), initialB, noRotation);
    const wrongRotation = await TenantSession.open(profile(a), initialA, async () => initialB);
    await wrongRotation.getRoleReference();
    const mismatchedRefreshRejected = await wrongRotation.refreshAccessToken().then(() => false, () => true);
    const mismatchedCacheCleared = await wrongRotation.getRoleReference().then(() => false, () => true);
    const rejected = await TenantSession.open(profile(b), initialA, noRotation).then(() => false, () => true);
    const wrongClient = createClientProfile({ ...profile(a), clientId: 'sapi-dotnet-probe' }, true);
    const wrongClientRejected = await TenantSession.open(wrongClient, initialA, noRotation).then(() => false, () => true);
    const roleA = await m.getRoleReference();
    const roleB = await n.getRoleReference();
    const referenceA = await m.api.getTenantRoleReference();
    const referenceB = await n.api.getTenantRoleReference({ knownRevision: referenceA.Data.Revision });
    const searchB = await n.api.lookupTenantRoles({ search: 'Role & B', take: 1 });
    const pathB = await n.api.retrieveTenantRole(searchB.Data.Entities[0].RoleId);
    const warehouse = await n.api.warehouseRetrieve({ EntityId: warehouseId });
    m.clear();
    const cacheCleared = await m.getRoleReference().then(() => false, () => true);
    const oldAccessCleared = await m.getAccessToken().then(() => false, () => true);
    n.clear();
    return {
      identities: [m.identity.TenantId, m.identity.OrganizationId, n.identity.TenantId, n.identity.OrganizationId],
      subjectMatches: m.identity.Subject === n.identity.Subject, partitionsDiffer: m.partition !== n.partition,
      rejected, wrongClientRejected, cacheCleared, oldAccessCleared, mismatchedRefreshRejected, mismatchedCacheCleared,
      roles: [roleA[0].RoleName, roleB[0].RoleName],
      referenceIsLocal: !referenceB.Data.Unchanged, revisionIsBigInt: typeof searchB.Revision === 'bigint',
      roleByPath: pathB.Data.Name, warehouse: [warehouse.Entity.WarehouseId, warehouse.Entity.Name],
    };
  }, { authority, a: { id: a.id }, b: { id: b.id }, warehouseId, initialA: refreshedA, initialB, webUrl });
  assert.deepEqual(sdkReceipt, {
    identities: [a.id, a.organization, b.id, b.organization], subjectMatches: true, partitionsDiffer: true,
    rejected: true, wrongClientRejected: true, cacheCleared: true, oldAccessCleared: true,
    mismatchedRefreshRejected: true, mismatchedCacheCleared: true,
    roles: ['Role & A', 'Role & B'],
    referenceIsLocal: true, revisionIsBigInt: true, roleByPath: 'Role & B', warehouse: [warehouseId, 'Warehouse B'],
  });

  stage = 'browser SDK Warehouse writes and SQL audit isolation';
  const writeReceipt = await page.evaluate(async ({ authority, warehouseId, refreshedA, initialB }) => {
    const { ApiClient } = await import('/typescript-sdk/src/generated-tenant.js');
    const { ApiError, ApiTransport } = await import('/typescript-sdk/src/transport.js');
    const client = access => new ApiClient(new ApiTransport(authority, () => access));
    const a = client(refreshedA.accessToken);
    const b = client(initialB.accessToken);
    const [firstA, firstB] = await Promise.all([
      a.warehouseRetrieve({ EntityId: warehouseId }),
      b.warehouseRetrieve({ EntityId: warehouseId }),
    ]);
    const status = promise => promise.then(() => 200, error => {
      if (error instanceof ApiError) return error.status;
      throw error;
    });
    const spoofedVersion = await status(a.warehouseUpdate({
      EntityId: warehouseId, Version: firstB.Entity.Version, Entity: { Name: 'Invalid overwrite' },
    }));
    const competingStatuses = await Promise.all([1, 2].map(index => status(a.warehouseUpdate({
      EntityId: warehouseId, Version: firstA.Entity.Version, Entity: { Name: 'Warehouse A race ' + index },
    }))));
    const [createA, createB] = await Promise.all([
      a.warehouseCreate({ Entity: { Code: 'SHARED-CREATE', Name: 'Created A' } }),
      b.warehouseCreate({ Entity: { Code: 'SHARED-CREATE', Name: 'Created B' } }),
    ]);
    const otherCatalog = await status(b.warehouseRetrieve({ EntityId: createA.EntityId }));
    await a.warehouseDelete(createA);
    const [afterA, afterB, retained] = await Promise.all([
      a.warehouseRetrieve({ EntityId: warehouseId }),
      b.warehouseRetrieve({ EntityId: warehouseId }),
      b.warehouseRetrieve({ EntityId: createB.EntityId }),
    ]);
    return {
      spoofedVersion, competingStatuses: competingStatuses.sort((x, y) => x - y), otherCatalog,
      newVersionA: afterA.Entity.Version !== firstA.Entity.Version,
      unchangedB: afterB.Entity.Version === firstB.Entity.Version && afterB.Entity.Name === 'Warehouse B',
      createdB: retained.Entity.Name,
    };
  }, { authority, warehouseId, refreshedA, initialB });
  assert.deepEqual(writeReceipt, {
    spoofedVersion: 409, competingStatuses: [200, 409], otherCatalog: 404,
    newVersionA: true, unchangedB: true, createdB: 'Created B',
  });
  for (const tenant of tenants) {
    const isA = tenant === a;
    sql(tenant.catalog, `
      IF (SELECT COUNT(*) FROM dbo.WarehouseMutationAudit) <> ${isA ? 3 : 1}
        OR (SELECT COUNT(DISTINCT CorrelationId) FROM dbo.WarehouseMutationAudit) <> ${isA ? 3 : 1}
        OR (SELECT COUNT(*) FROM dbo.WarehouseMutationAudit WHERE Operation = 'Update') <> ${isA ? 1 : 0}
        OR (SELECT COUNT(*) FROM dbo.WarehouseMutationAudit WHERE Operation = 'Delete') <> ${isA ? 1 : 0}
        OR EXISTS (SELECT 1 FROM dbo.WarehouseMutationAudit WHERE TenantId <> '${tenant.id}'
            OR OrganizationId <> '${tenant.organization}' OR ClientId <> 'sapi-web-probe' OR ActorUserId <> ${actorId}
            OR (Operation = 'Update' AND OwnerUserId IS NOT NULL)
            OR (Operation <> 'Update' AND (OwnerUserId IS NULL OR OwnerUserId <> ActorUserId))
            OR LEN(CorrelationId) = 0)
        OR (SELECT COUNT(*) FROM dbo.Warehouses WHERE Code = 'SHARED-CREATE') <> ${isA ? 0 : 1}
        THROW 50000, 'Warehouse SQL audit or catalog isolation differs', 1;
    `);
  }
  console.log('HTTP write receipts: cross-catalog version 409, competing updates 200/409, cross-ID lookup 404. SQL audit: A 3 commits, B 1 commit.');

  stage = 'suspend and restore A while web B stays authorized';
  const suspend = ['--tenant-registry', 'suspend', a.organization, randomUUID(), a.id];
  const restore = ['--tenant-registry', 'restore', a.organization, randomUUID(), a.id, randomUUID()];
  assert.equal(JSON.parse(hostCommand(...suspend)).State, 'SUSPENDED');
  const statuses = () => page.evaluate(async ({ authority, refreshedA, initialB }) => Promise.all(
    [refreshedA, initialB].map(async tokens => {
      const response = await fetch(authority + '/api/v1/me', {
        headers: { Authorization: 'Bearer ' + tokens.accessToken }, cache: 'no-store', credentials: 'omit',
      });
      return response.status;
    })), { authority, refreshedA, initialB });
  assert.deepEqual(await statuses(), [401, 200]);
  assert.equal(JSON.parse(hostCommand(...restore)).State, 'ACTIVE');
  assert.deepEqual(await statuses(), [401, 200]);
  console.log('HTTP lifecycle receipts: old A 401 and B 200 during suspend and after restore.');

  await page.locator('#workspace-refresh').click({ timeout });
  await page.locator('#session-status[data-code="SessionRefreshed"]').waitFor({ timeout });
  await page.locator('#session-logout').click({ timeout });
  await page.locator('#session-status[data-code="CurrentSessionRevoked"]').waitFor({ timeout });
  await page.reload({ timeout });
  await page.locator('#warehouse-sign-in').waitFor({ timeout });
  assert.equal(await page.locator('#workspace').isVisible(), false);
  for (const tenant of tenants)
    sql(tenant.catalog, "IF EXISTS (SELECT 1 FROM dbo.Warehouses WHERE Code = 'DRAFT-A') THROW 50000, 'Unexpected draft write', 1;");
  console.log('Web and TypeScript: SQL A/B switch, bound refresh, scoped role cache, draft isolation, revoke and reload passed.');

  stage = 'native sign in A, switch B, restart from B vault and revoke';
  const nativeEnv = {
    ...publicEnv, SAPI_PROBE_BROWSER_STDIO: '1', SAPI_PROBE_TOKEN_DIRECTORY: scratch, SAPI_PROBE_MEMORY_ONLY: '0',
  };
  // Development proof clients permit Warehouse and offline_access. The native role cache is covered by the SDK SQL test.
  const native = tenant => start('dotnet', [nativeDll, 'warehouse'], { ...nativeEnv, SAPI_PROBE_TENANT_ID: tenant.id });
  const nativePage = await (await browser.newContext()).newPage();
  let cli = native(a);
  await nativeSignIn(cli, nativePage, a);
  await command(cli, 'show ' + warehouseId, 'Warehouse A race ');
  await command(cli, 'refresh', 'Refresh succeeded.');
  await command(cli, 'new', 'Ready.');
  await command(cli, 'set name Unsaved A', 'Ready.');
  await command(cli, 'tenant ' + b.id, 'Use discard or save');
  await command(cli, 'discard', 'Ready.');
  cli.write('tenant ' + b.id);
  await nativeSignIn(cli, nativePage, b);
  await command(cli, 'show ' + warehouseId, 'Warehouse B');
  await command(cli, 'draft', 'Use new or edit to open a draft.');
  await command(cli, 'refresh', 'Refresh succeeded.');
  cli.write('exit');
  assert.equal((await cli.exited)[0], 0);
  assert.equal((await readdir(scratch)).filter(name => name.endsWith('.dpapi')).length, 1);
  cli = native(b);
  const resumed = await cli.until(line => line === 'Ready.' || line.startsWith('AUTHORIZE '));
  assert(resumed.includes('Stored session resumed.') && !resumed.some(line => line.startsWith('AUTHORIZE ')));
  await command(cli, 'show ' + warehouseId, 'Warehouse B');
  await command(cli, 'logout', 'Server revocation confirmed.');
  assert.equal((await readdir(scratch)).filter(name => name.endsWith('.dpapi')).length, 0);
  await command(cli, 'list', 'Sign in again.');
  cli.write('exit');
  assert.equal((await cli.exited)[0], 0);
  console.log('Native and .NET: SQL A/B switch, refresh, draft isolation, DPAPI resume and revoke passed.');
} catch (error) {
  const safe = /^(Tenant[A-Za-z]+|SQL Server error \d+|sqlcmd failed|Host command failed|Expected a process signal)$/.test(error.message);
  console.error('Tenant process proof failed at ' + stage + ' (' + (safe ? error.message : error.name) + ').');
  if (error.stack) console.error(error.stack.split('\n').filter(line => /^\s+at .*tenant-sdk-proof\.mjs:\d+/.test(line)).join('\n'));
  process.exitCode = 1;
} finally {
  await browser?.close();
  await Promise.all(children.reverse().map(child => child.stop()));
  await rm(scratch, { recursive: true, force: true });
  for (const database of [...tenants.map(tenant => tenant.catalog), control])
    sql('master', `IF DB_ID('${database}') IS NOT NULL BEGIN ALTER DATABASE [${database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [${database}]; END;`);
}
