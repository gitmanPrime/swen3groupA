type DocumentListItem = {
    id: string;
    fileName: string;
    description: string | null;
};

export const sampleDocuments: DocumentListItem[] = [
    {
        id: 'sample-1',
        fileName: 'Project brief.pdf',
        description: 'Scope and deliverables for the semester project.',
    },
    {
        id: 'sample-2',
        fileName: 'Meeting notes.pdf',
        description: null,
    },
];