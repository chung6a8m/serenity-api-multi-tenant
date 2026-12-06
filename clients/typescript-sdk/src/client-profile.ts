export interface ClientProfileSettings {
  authority: string;
  clientId: string;
  scopes: readonly string[];
  redirectUri: string;
  tenantId?: string;
}

export interface ClientProfile extends Readonly<ClientProfileSettings> {
  sessionPartition(subject: string): string;
}

export function createClientProfile(settings: ClientProfileSettings, developmentLoopback = false): ClientProfile {
  const authority = new URL(settings.authority);
  const redirect = new URL(settings.redirectUri);
  if (authority.protocol !== 'https:' || authority.pathname !== '/' ||
      authority.username || authority.password || authority.search || authority.hash) {
    throw new TypeError('The authority must be an HTTPS origin.');
  }
  const loopback = developmentLoopback && redirect.protocol === 'http:' &&
    (redirect.hostname === '127.0.0.1' || redirect.hostname === '[::1]') && !!redirect.port;
  if ((!loopback && redirect.protocol !== 'https:') || redirect.username || redirect.password || redirect.hash ||
      /[\\*#@]/.test(settings.redirectUri)) {
    throw new TypeError('Invalid client redirect URI.');
  }
  const { clientId } = settings;
  const tenantId = settings.tenantId === undefined ? undefined : canonicalTenantId(settings.tenantId);
  if (!/^[A-Za-z0-9._~-]{1,100}$/.test(clientId)) throw new TypeError('Invalid public client identifier.');
  const scopes = Object.freeze([...new Set(settings.scopes)].sort());
  if (!scopes.length || scopes.some(scope => !/^[\x21\x23-\x5b\x5d-\x7e]+$/.test(scope))) {
    throw new TypeError('Invalid OAuth scope list.');
  }
  return Object.freeze({
    authority: authority.origin,
    clientId,
    scopes,
    redirectUri: redirect.href,
    ...(tenantId === undefined ? {} : { tenantId }),
    sessionPartition(subject: string) {
      if (typeof subject !== 'string' || !subject.trim()) throw new TypeError('A stable subject is required.');
      return JSON.stringify(tenantId === undefined ? [authority.origin, clientId, subject] :
        [authority.origin, clientId, tenantId, subject]);
    },
  });
}

export function canonicalTenantId(value: string): string {
  if (typeof value !== 'string' || !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(value) ||
      value === '00000000-0000-0000-0000-000000000000') {
    throw new TypeError('A non-empty tenant UUID is required.');
  }
  return value.toLowerCase();
}
