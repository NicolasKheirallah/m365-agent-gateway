/**
 * Zero-dependency Web Crypto OIDC + PKCE (S256) browser sign-in helper for Microsoft Entra ID (AGW-AUTH-017).
 * Generates a high-entropy PKCE verifier/challenge and builds the Entra v2.0 authorize URL without external SDK bloat.
 */

export interface OidcPkceConfig {
  authorityHost: string;
  tenantId: string;
  clientId: string;
  redirectUri: string;
  scope: string;
}

export interface PkcePair {
  verifier: string;
  challenge: string;
  state: string;
}

function base64UrlEncode(bytes: Uint8Array): string {
  let binary = '';
  for (let i = 0; i < bytes.length; i += 1) {
    binary += String.fromCharCode(bytes[i]!);
  }
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

export async function generatePkcePair(): Promise<PkcePair> {
  const verifierBytes = new Uint8Array(32);
  const stateBytes = new Uint8Array(16);
  crypto.getRandomValues(verifierBytes);
  crypto.getRandomValues(stateBytes);

  const verifier = base64UrlEncode(verifierBytes);
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier));
  const challenge = base64UrlEncode(new Uint8Array(digest));
  const state = base64UrlEncode(stateBytes);
  return { verifier, challenge, state };
}

export function buildEntraAuthorizeUrl(config: OidcPkceConfig, pkce: PkcePair): string {
  const host = config.authorityHost.replace(/\/+$/, '');
  const url = new URL(`${host}/${encodeURIComponent(config.tenantId)}/oauth2/v2.0/authorize`);
  url.searchParams.set('client_id', config.clientId);
  url.searchParams.set('response_type', 'code');
  url.searchParams.set('redirect_uri', config.redirectUri);
  url.searchParams.set('response_mode', 'query');
  url.searchParams.set('scope', config.scope);
  url.searchParams.set('state', pkce.state);
  url.searchParams.set('code_challenge', pkce.challenge);
  url.searchParams.set('code_challenge_method', 'S256');
  url.searchParams.set('prompt', 'select_account');
  return url.toString();
}
