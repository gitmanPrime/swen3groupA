import { StatusBar } from 'expo-status-bar';
import { BackHandler, FlatList, Pressable, ScrollView, StyleSheet, Text } from 'react-native';
import { SafeAreaProvider, SafeAreaView } from 'react-native-safe-area-context';
import { loadSampleDocuments, type DocumentListItem } from './sample-documents';
import { useEffect, useState } from 'react';

type DocumentListState =
    | { status: 'loading' }
    | { status: 'ready'; documents: DocumentListItem[] }
    | { status: 'error' };

export default function App() {
    const [selectedId, setSelectedId] = useState<string | null>(null);
    const [list, setList] = useState<DocumentListState>({ status: 'loading' });
    const [attempt, setAttempt] = useState(0);

    const documents = list.status === 'ready' ? list.documents : [];
    const selectedDocument = documents.find((document) => document.id === selectedId);

    useEffect(() => {
        let active = true;

        loadSampleDocuments().then(
            (loadedDocuments) => {
                if (active) setList({ status: 'ready', documents: loadedDocuments });
            },
            () => {
                if (active) setList({ status: 'error' });
            },
        );

        return () => {
            active = false;
        };
    }, [attempt]);

    useEffect(() => {
        if (selectedId === null) return;

        const subscription = BackHandler.addEventListener('hardwareBackPress', () => {
            setSelectedId(null);
            return true;
        });

        return () => subscription.remove();
    }, [selectedId]);

    return (
        <SafeAreaProvider>
            <SafeAreaView style={styles.screen}>
                <StatusBar style="dark" />

                {selectedDocument ? (
                    <ScrollView>
                        <Pressable
                            accessibilityRole="button"
                            onPress={() => setSelectedId(null)}
                            style={styles.backButton}
                        >
                            <Text style={styles.backLabel}>Back to documents</Text>
                        </Pressable>

                        <Text style={styles.title} accessibilityRole="header">
                            {selectedDocument.fileName}
                        </Text>
                        <Text style={styles.secondary}>
                            {selectedDocument.description ?? 'No description.'}
                        </Text>

                        <Text style={styles.sectionTitle} accessibilityRole="header">
                            Summary
                        </Text>
                        <Text style={styles.secondary}>
                            {selectedDocument.summary ?? 'No summary available.'}
                        </Text>
                    </ScrollView>
                ) : (
                    <>
                        <Text style={styles.title} accessibilityRole="header">
                            Documents
                        </Text>

                        <FlatList
                            data={documents}
                            keyExtractor={(document) => document.id}
                                ListEmptyComponent={
                                    list.status === 'error' ? (
                                        <>
                                            <Text style={styles.secondary}>Could not load documents.</Text>
                                            <Pressable
                                                accessibilityRole="button"
                                                style={styles.backButton}
                                                onPress={() => {
                                                    setList({ status: 'loading' });
                                                    setAttempt((previous) => previous + 1);
                                                }}
                                            >
                                                <Text style={styles.backLabel}>Retry</Text>
                                            </Pressable>
                                        </>
                                    ) : (
                                        <Text style={styles.secondary} accessibilityLiveRegion="polite">
                                            {list.status === 'loading' ? 'Loading documents…' : 'No documents yet.'}
                                        </Text>
                                    )
                                }
                            renderItem={({ item }) => (
                                <Pressable
                                    accessibilityRole="button"
                                    onPress={() => setSelectedId(item.id)}
                                    style={styles.row}
                                >
                                    <Text style={styles.fileName}>{item.fileName}</Text>
                                    {item.description && (
                                        <Text style={styles.secondary}>{item.description}</Text>
                                    )}
                                </Pressable>
                            )}
                        />
                    </>
                )}
            </SafeAreaView>
        </SafeAreaProvider>
    );
}

const styles = StyleSheet.create({
    screen: { flex: 1, backgroundColor: '#fff', paddingHorizontal: 20 },
    title: { fontSize: 28, fontWeight: '700', color: '#111827', marginVertical: 16 },
    row: { paddingVertical: 14, borderBottomWidth: 1, borderBottomColor: '#e5e7eb' },
    fileName: { fontSize: 16, fontWeight: '600', color: '#111827' },
    secondary: { fontSize: 14, color: '#4b5563', marginTop: 4 },
    backButton: { alignSelf: 'flex-start', paddingVertical: 14 },
    backLabel: { fontSize: 16, fontWeight: '600', color: '#1d4ed8' },
    sectionTitle: { fontSize: 18, fontWeight: '600', color: '#111827', marginTop: 24 },
});