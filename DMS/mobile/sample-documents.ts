export type DocumentListItem = {
    id: string;
    fileName: string;
    description: string | null;
    summary: string | null;
};

export const sampleDocuments: DocumentListItem[] = [
    {
        id: 'sample-1',
        fileName: 'Project brief.pdf',
        description: 'Scope and deliverables for the semester project.',
        summary: 'The project covers document upload, search, and automatic summaries.',
    },
    {
        id: 'sample-2',
        fileName: 'Meeting notes.pdf',
        description: null,
        summary: null,
    },
];

export async function loadSampleDocuments(): Promise<DocumentListItem[]> {
    return sampleDocuments;
}