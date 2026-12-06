import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createClientProfile } from '../dist/client-profile.js';
import { TenantSession } from '../dist/tenant-session.js';

const tenantId = 'a0000000-0000-4000-8000-000000000001';
const organizationId = 'a0000000-0000-4000-8000-000000000002';
const profile = createClientProfile({
  authority: 'https://localhost.test',
  clientId: 'tenant-proof',
  scopes: ['warehouse.read', 'offline_access'],
  redirectUri: 'https://client.test/callback', tenantId,
});
const tokens = { accessToken: 'initial-access', refreshToken: 'initial-refresh', expiresInSeconds: 600 };
const identity = {
  Subject: 'user', DisplayName: 'User', ClientId: profile.clientId,
  TenantId: tenantId, OrganizationId: organizationId, Permissions: [], Operations: [],
};

test('retired tenant session cannot deliver an in-flight API result', async () => {
  const started = Promise.withResolvers();
  const response = Promise.withResolvers();
  const fetcher = async url => {
    if (url.pathname === '/api/v1/me') return Response.json(identity);
    started.resolve();
    return response.promise;
  };
  const session = await TenantSession.open(profile, tokens, () => assert.fail('unexpected refresh'), { fetcher });
  const pending = session.api.warehouseRetrieve({ EntityId: organizationId });
  await started.promise;
  session.clear();
  response.resolve(Response.json({ Entity: { Name: 'Old tenant' } }));
  await assert.rejects(pending, { name: 'AbortError' });
});

test('refresh keeps the verified binding even if the supplied profile is mutated', async () => {
  const mutable = { ...profile };
  const urls = [];
  const fetcher = async url => {
    urls.push(url.origin);
    return Response.json(identity);
  };
  const session = await TenantSession.open(mutable, tokens, async () => ({
    ...tokens, accessToken: 'replacement-access', refreshToken: 'replacement-refresh',
  }), { fetcher });
  mutable.authority = 'https://different.test';
  mutable.tenantId = organizationId;
  mutable.clientId = 'different-client';
  assert.equal(await session.refreshAccessToken(), 'replacement-access');
  assert.deepEqual(urls, [profile.authority, profile.authority]);
  assert.equal(session.partition, profile.sessionPartition(identity.Subject));
  session.clear();
});
