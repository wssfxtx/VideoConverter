import { dotnet } from './_framework/dotnet.js';

const is_browser = typeof window !== 'undefined';
if (!is_browser) throw new Error('Expected to be running in a browser');

const dotnetRuntime = await dotnet
    .withDiagnosticTracing(false)
    .withApplicationArgumentsFromQuery()
    .create();

const config = dotnetRuntime.getConfig();

globalThis.VideoConverterWeb = {
    getBaseUrl: () => window.location.origin,
    getStorageItem: (k) => window.localStorage.getItem(k),
    setStorageItem: (k, v) => window.localStorage.setItem(k, v),
    triggerDownload: (url) => {
        const a = document.createElement('a');
        a.href = url;
        a.download = '';
        document.body.appendChild(a);
        a.click();
        document.body.removeChild(a);
    }
};

await dotnetRuntime.runMain(config.mainAssemblyName, [globalThis.location.href]);
