import { createRoot } from 'react-dom/client';
import '@fontsource/instrument-sans/latin-400.css';
import '@fontsource/instrument-sans/latin-500.css';
import '@fontsource/instrument-sans/latin-600.css';
import '@fontsource/instrument-sans/latin-700.css';
import '@fontsource/ibm-plex-mono/latin-400.css';
import { App } from './app/app';
import './ui/styles.css';

createRoot(document.getElementById('root')!).render(<App />);
