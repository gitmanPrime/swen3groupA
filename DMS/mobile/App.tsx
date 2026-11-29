import { StatusBar } from 'expo-status-bar';
import { FlatList, StyleSheet, Text, View } from 'react-native';
import { SafeAreaProvider, SafeAreaView } from 'react-native-safe-area-context';
import { sampleDocuments } from './sample-documents';

export default function App() {
    return (
        <SafeAreaProvider>
            <SafeAreaView style={styles.screen}>
                <StatusBar style="dark" />
                <Text style={styles.title} accessibilityRole="header">
                    Documents
                </Text>

                <FlatList
                    data={sampleDocuments}
                    keyExtractor={(document) => document.id}
                    ListEmptyComponent={<Text style={styles.secondary}>No documents yet.</Text>}
                    renderItem={({ item }) => (
                        <View style={styles.row}>
                            <Text style={styles.fileName}>{item.fileName}</Text>
                            {item.description && (
                                <Text style={styles.secondary}>{item.description}</Text>
                            )}
                        </View>
                    )}
                />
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
});