import { AuthRequest, CodeChallengeMethod, exchangeCodeAsync, Prompt } from 'expo-auth-session';

const api = 'http://localhost:8081/api';
const issuer = 'http://localhost:8082/realms/dms';
const clientId = 'dms-frontend';
const redirectUri = 'dms-mobile://oauth';
const endpoints = {
    authorizationEndpoint: `${issuer}/protocol/openid-connect/auth`,
    tokenEndpoint: `${issuer}/protocol/openid-connect/token`,
};

export type Document = {
    id: string;
    fileName: string;
    description: string | null;
    status: string;
    summary: string | null;
};

export class ApiError extends Error {}

export async function signIn(): Promise<string | null> {
    const request = new AuthRequest({
        clientId,
        redirectUri,
        scopes: ['openid'],
        usePKCE: true,
        codeChallengeMethod: CodeChallengeMethod.S256,
        prompt: Prompt.Login,
    });
    const result = await request.promptAsync(endpoints);
    if (result.type === 'cancel' || result.type === 'dismiss') return null;
    if (result.type !== 'success' || !result.params.code || !request.codeVerifier) {
        throw new Error('Keycloak did not return an authorization code.');
    }

    const token = await exchangeCodeAsync({
        clientId,
        redirectUri,
        code: result.params.code,
        extraParams: { code_verifier: request.codeVerifier },
    }, endpoints);
    return token.accessToken;
}

async function get<T>(path: string, token: string, signal: AbortSignal): Promise<T> {
    const response = await fetch(`${api}${path}`, {
        headers: { Accept: 'application/json', Authorization: `Bearer ${token}` },
        signal,
    });
    if (response.status === 401) throw new ApiError('Your session expired. Sign out and sign in again.');
    if (response.status === 404) throw new ApiError('This document could not be found.');
    if (!response.ok) throw new ApiError(`DMS request failed (HTTP ${response.status}).`);
    return response.json();
}

export function listDocuments(token: string, signal: AbortSignal) {
    return get<Document[]>('/documents', token, signal);
}

export function getDocument(id: string, token: string, signal: AbortSignal) {
    return get<Document>(`/documents/${encodeURIComponent(id)}`, token, signal);
}
