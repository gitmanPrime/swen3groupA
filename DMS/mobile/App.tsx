import { StatusBar } from 'expo-status-bar';
import { useEffect, useState } from 'react';
import { BackHandler, FlatList, Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import { SafeAreaProvider, SafeAreaView } from 'react-native-safe-area-context';
import { ApiError, getDocument, listDocuments, signIn, type Document } from './dms-api';

type LoadState<T> =
    | { status: 'loading' }
    | { status: 'ready'; value: T }
    | { status: 'error'; message: string };

function useResource<T>(load: (signal: AbortSignal) => Promise<T>, dependencies: readonly unknown[]) {
    const [state, setState] = useState<LoadState<T>>({ status: 'loading' });
    const [attempt, setAttempt] = useState(0);

    useEffect(() => {
        const controller = new AbortController();
        let current = true;
        const timeout = setTimeout(() => controller.abort(), 15000);
        load(controller.signal).then(
            (value) => { if (current) setState({ status: 'ready', value }); },
            (error: unknown) => {
                if (!current) return;
                const message = error instanceof ApiError ? error.message : 'Could not reach the DMS API.';
                setState({ status: 'error', message });
            },
        ).finally(() => clearTimeout(timeout));

        return () => {
            current = false;
            clearTimeout(timeout);
            controller.abort();
        };
    }, [attempt, ...dependencies]);

    function reload() {
        setState({ status: 'loading' });
        setAttempt((previous) => previous + 1);
    }

    return { state, reload };
}

export default function App() {
    const [token, setToken] = useState<string | null>(null);
    const [signingIn, setSigningIn] = useState(false);
    const [loginError, setLoginError] = useState<string | null>(null);

    async function logIn() {
        setSigningIn(true);
        setLoginError(null);
        try {
            setToken(await signIn());
        } catch {
            setLoginError('Could not sign in. Check that Keycloak is running and try again.');
        } finally {
            setSigningIn(false);
        }
    }

    return (
        <SafeAreaProvider>
            <SafeAreaView style={styles.screen}>
                <StatusBar style="dark" />
                {token ? (
                    <Documents token={token} signOut={() => setToken(null)} />
                ) : (
                    <>
                        <Text style={styles.title} accessibilityRole="header">DMS</Text>
                        <Text style={styles.secondary}>Sign in to browse documents and their summaries.</Text>
                        <Action label={signingIn ? 'Signing in…' : 'Sign in'} onPress={logIn} disabled={signingIn} />
                        {loginError && <Text style={styles.secondary} accessibilityRole="alert">{loginError}</Text>}
                    </>
                )}
            </SafeAreaView>
        </SafeAreaProvider>
    );
}

function Documents({ token, signOut }: { token: string; signOut: () => void }) {
    const [selectedId, setSelectedId] = useState<string | null>(null);
    const { state, reload } = useResource((signal) => listDocuments(token, signal), [token]);

    useEffect(() => {
        if (selectedId === null) return;
        const subscription = BackHandler.addEventListener('hardwareBackPress', () => {
            setSelectedId(null);
            return true;
        });
        return () => subscription.remove();
    }, [selectedId]);

    if (selectedId !== null) {
        return <DocumentDetails key={selectedId} id={selectedId} token={token} back={() => setSelectedId(null)} />;
    }

    return (
        <>
            <Text style={styles.title} accessibilityRole="header">Documents</Text>
            <View style={styles.actions}>
                <Action label="Refresh" onPress={reload} disabled={state.status === 'loading'} />
                <Action label="Sign out" onPress={signOut} />
            </View>
            {state.status === 'ready' ? (
                <FlatList
                    data={state.value}
                    keyExtractor={(document) => document.id}
                    ListEmptyComponent={<Text style={styles.secondary}>No documents yet.</Text>}
                    renderItem={({ item }) => (
                        <Pressable accessibilityRole="button" onPress={() => setSelectedId(item.id)} style={styles.row}>
                            <Text style={styles.fileName}>{item.fileName}</Text>
                            {item.description && <Text style={styles.secondary}>{item.description}</Text>}
                        </Pressable>
                    )}
                />
            ) : <LoadMessage state={state} loading="Loading documents…" retry={reload} />}
        </>
    );
}

function DocumentDetails({ id, token, back }: { id: string; token: string; back: () => void }) {
    const { state, reload } = useResource((signal) => getDocument(id, token, signal), [id, token]);

    return (
        <ScrollView>
            <Action label="Back to documents" onPress={back} />
            {state.status === 'ready' ? (
                <>
                    <Text style={styles.title} accessibilityRole="header">{state.value.fileName}</Text>
                    <Text style={styles.secondary}>{state.value.description ?? 'No description.'}</Text>
                    <Text style={styles.secondary}>Status: {state.value.status}</Text>
                    <Text style={styles.sectionTitle} accessibilityRole="header">Summary</Text>
                    <Text style={styles.secondary}>{state.value.summary || 'No summary available yet.'}</Text>
                    <Action label="Refresh details" onPress={reload} />
                </>
            ) : <LoadMessage state={state} loading="Loading document…" retry={reload} />}
        </ScrollView>
    );
}

function LoadMessage({ state, loading, retry }: {
    state: Exclude<LoadState<Document | Document[]>, { status: 'ready' }>;
    loading: string;
    retry: () => void;
}) {
    return state.status === 'loading' ? (
        <Text style={styles.secondary} accessibilityLiveRegion="polite">{loading}</Text>
    ) : (
        <>
            <Text style={styles.secondary} accessibilityRole="alert">{state.message}</Text>
            <Action label="Retry" onPress={retry} />
        </>
    );
}

function Action({ label, onPress, disabled }: { label: string; onPress: () => void; disabled?: boolean }) {
    return (
        <Pressable accessibilityRole="button" disabled={disabled} onPress={onPress} style={styles.button}>
            <Text style={[styles.buttonLabel, disabled && styles.secondary]}>{label}</Text>
        </Pressable>
    );
}

const styles = StyleSheet.create({
    screen: { flex: 1, backgroundColor: '#fff', paddingHorizontal: 20 },
    title: { fontSize: 28, fontWeight: '700', color: '#111827', marginVertical: 16 },
    row: { paddingVertical: 14, borderBottomWidth: 1, borderBottomColor: '#e5e7eb' },
    fileName: { fontSize: 16, fontWeight: '600', color: '#111827' },
    secondary: { fontSize: 14, color: '#4b5563', marginTop: 4 },
    actions: { flexDirection: 'row', gap: 24 },
    button: { alignSelf: 'flex-start', paddingVertical: 14 },
    buttonLabel: { fontSize: 16, fontWeight: '600', color: '#1d4ed8' },
    sectionTitle: { fontSize: 18, fontWeight: '600', color: '#111827', marginTop: 24 },
});
