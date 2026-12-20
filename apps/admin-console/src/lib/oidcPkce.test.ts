import { describe, expect, it } from 'vitest';
import { buildEntraAuthorizeUrl, generatePkcePair } from './oidcPkce';

describe('oidcPkce (AGW-AUTH-017)', () => {
  it('generates S256 PKCE verifier/challenge and valid Entra v2.0 authorize URL', async () => {
    const pkce = await generatePkcePair();
    expect(pkce.verifier.length).toBeGreaterThanOrEqual(43);
    expect(pkce.challenge.length).toBeGreaterThanOrEqual(43);
    expect(pkce.state.length).toBeGreaterThanOrEqual(16);
    expect(pkce.challenge).not.toBe(pkce.verifier);

    const url = new URL(
      buildEntraAuthorizeUrl(
        {
          authorityHost: 'https://login.microsoftonline.com',
          tenantId: '11111111-1111-1111-1111-111111111111',
          clientId: '22222222-2222-2222-2222-222222222222',
          redirectUri: 'https://gw.contoso.example/admin/',
          scope: 'openid profile api://gw/access_as_user',
        },
        pkce,
      ),
    );
    expect(url.pathname).toBe('/11111111-1111-1111-1111-111111111111/oauth2/v2.0/authorize');
    expect(url.searchParams.get('code_challenge_method')).toBe('S256');
    expect(url.searchParams.get('code_challenge')).toBe(pkce.challenge);
    expect(url.searchParams.get('state')).toBe(pkce.state);
  });
});
