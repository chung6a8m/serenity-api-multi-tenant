import { canonicalTenantId, createClientProfile, type ClientProfile } from './client-profile.js';
import { ApiClient, type TenantMeResponse } from './generated-tenant.js';
import { ReauthenticationRequired, RefreshSession, type TokenSet } from './refresh-session.js';
import { RoleReferenceCache } from './role-reference-cache.js';
import { ApiProtocolError, ApiTransport } from './transport.js';

/** A verified token family. Clear this session before authorizing a different tenant. */
export class TenantSession {
  readonly api: ApiClient;
  readonly partition: string;
  readonly identity: Readonly<TenantMeResponse>;
  readonly #session: RefreshSession;
  readonly #roles: RoleReferenceCache;
  readonly #lifetime = new AbortController();

  private constructor(profile: ClientProfile, identity: TenantMeResponse, initial: TokenSet,
    rotate: (previous: string) => Promise<TokenSet>, fetcher: typeof fetch | undefined) {
    this.identity = Object.freeze({ ...identity });
    this.partition = profile.sessionPartition(identity.Subject);
    this.#session = new RefreshSession(initial, async previous => {
      try {
        const replacement = await rotate(previous);
        this.#lifetime.signal.throwIfAborted();
        if (!replacement.refreshToken.trim() || replacement.refreshToken === previous ||
            !Number.isFinite(replacement.expiresInSeconds) || replacement.expiresInSeconds <= 0)
          throw new ReauthenticationRequired();
        await verify(profile, replacement.accessToken, fetcher, this.#lifetime.signal, identity);
        return replacement;
      } catch (error) {
        this.#roles.setClient(undefined);
        throw error;
      }
    });
    this.api = new ApiClient(new ApiTransport(profile.authority, this.#session.getAccessToken, fetcher, status => {
      if (status === 401) this.clear();
    }, this.#lifetime.signal));
    const revisionPrefix = identity.TenantId.replaceAll('-', '') + ':';
    this.#roles = new RoleReferenceCache({
      adminRoleReference: async ({ KnownRevision }, signal) => {
        const { Data } = await this.api.getTenantRoleReference({ knownRevision: KnownRevision ?? undefined }, signal);
        if (!Data?.Revision?.startsWith(revisionPrefix))
          throw new ApiProtocolError('Role reference belongs to a different tenant');
        return Data;
      },
    });
  }

  static async open(profile: ClientProfile, initial: TokenSet, rotate: (previous: string) => Promise<TokenSet>,
    options: { expectedSubject?: string; fetcher?: typeof fetch; signal?: AbortSignal } = {}): Promise<TenantSession> {
    const binding = createClientProfile(profile, new URL(profile.redirectUri).protocol === 'http:');
    if (!binding.tenantId) throw new TypeError('The profile must select a tenant.');
    const identity = await verify(binding, initial.accessToken, options.fetcher, options.signal);
    if (options.expectedSubject !== undefined && options.expectedSubject !== identity.Subject)
      throw new ReauthenticationRequired();
    options.signal?.throwIfAborted();
    return new TenantSession(binding, identity, initial, rotate, options.fetcher);
  }

  readonly getAccessToken = (signal?: AbortSignal) => this.#session.getAccessToken(signal);
  readonly refreshAccessToken = (signal?: AbortSignal) => this.#session.refreshAccessToken(signal);
  readonly getRoleReference = () => this.#roles.get(false);
  readonly invalidateRoleReference = () => this.#roles.invalidate();

  async signOut(allTenantSessions = false, signal?: AbortSignal): Promise<void> {
    try {
      if (allTenantSessions) await this.api.revokeAllSessions({}, signal);
      else {
        const sessions = (await this.api.listSessions(signal)).Entities.filter(item => item.IsCurrent);
        if (sessions.length !== 1) throw new ApiProtocolError('Expected one current session');
        await this.api.revokeSession({ SessionId: sessions[0].SessionId }, signal);
      }
    } finally {
      this.clear();
    }
  }

  clear(): void {
    this.#session.clear();
    this.#roles.setClient(undefined);
    this.#lifetime.abort();
  }
}

async function verify(profile: ClientProfile, token: string, fetcher: typeof fetch | undefined, signal?: AbortSignal,
  previous?: TenantMeResponse): Promise<TenantMeResponse> {
  if (!token.trim()) throw new ReauthenticationRequired();
  const api = new ApiClient(new ApiTransport(profile.authority, () => token, fetcher));
  const timeout = AbortSignal.timeout(10_000);
  const identity = await api.getMe(signal ? AbortSignal.any([signal, timeout]) : timeout);
  let tenant: string;
  let organization: string;
  try {
    tenant = canonicalTenantId(identity.TenantId);
    organization = canonicalTenantId(identity.OrganizationId);
  } catch {
    throw new ReauthenticationRequired();
  }
  if (tenant !== profile.tenantId || identity.ClientId !== profile.clientId ||
      typeof identity.Subject !== 'string' || !identity.Subject.trim() ||
      (previous && (identity.Subject !== previous.Subject || organization !== previous.OrganizationId)))
    throw new ReauthenticationRequired();
  return { ...identity, TenantId: tenant, OrganizationId: organization };
}
