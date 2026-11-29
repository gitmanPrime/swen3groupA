import { StatusBar } from 'expo-status-bar';
import { BackHandler, FlatList, Pressable, ScrollView, StyleSheet, Text } from 'react-native';
import { SafeAreaProvider, SafeAreaView } from 'react-native-safe-area-context';
import { sampleDocuments } from './sample-documents';
import { useEffect, useState } from 'react';

export default function App() {
    const [selectedId, setSelectedId] = useState<string | null>(null);
    const selectedDocument = sampleDocuments.find((document) => document.id === selectedId);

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
                            data={sampleDocuments}
                            keyExtractor={(document) => document.id}
                            ListEmptyComponent={
                                <Text style={styles.secondary}>No documents yet.</Text>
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