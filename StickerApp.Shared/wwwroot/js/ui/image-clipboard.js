// Pictures on the browser's clipboard, and Ctrl/Cmd+C and V in the layer editor.
const tooLarge = 'The copied image is too large.';

async function bytesOf(blob, maxBytes) {
    if (blob.size > maxBytes) throw new Error(tooLarge);
    return new Uint8Array(await blob.arrayBuffer());
}

export async function read(maxBytes) {
    if (!navigator.clipboard?.read) throw new Error('This browser cannot paste with a button. Press Ctrl+V or Cmd+V instead.');
    let items;
    try { items = await navigator.clipboard.read(); }
    catch (error) {
        if (error.name === 'NotAllowedError') throw new Error('Allow clipboard access for this page, or press Ctrl+V or Cmd+V instead.');
        throw error;
    }
    for (const item of items) {
        const type = item.types.find(value => value.startsWith('image/'));
        if (type) return bytesOf(await item.getType(type), maxBytes);
    }
    return null;
}

export async function write(bytes, mimeType) {
    if (!navigator.clipboard?.write) throw new Error('This browser cannot copy images.');
    await navigator.clipboard.write([new ClipboardItem({ [mimeType]: new Blob([bytes], { type: mimeType }) })]);
}

/** Text fields keep their own copy and paste. */
const editsText = target => target instanceof Element && !!target.closest('textarea, input:not([type=checkbox],[type=range],[type=color],[type=file]), [contenteditable=true]');

export function watch(dialog, reference, maxBytes) {
    const ours = event => dialog.open && !event.defaultPrevented && !editsText(event.target)
        // Another dialog on top of the editor has its own content.
        && [...document.querySelectorAll('dialog[open]')].at(-1) === dialog;
    const paste = async event => {
        if (!ours(event)) return;
        const file = [...event.clipboardData?.files ?? []].find(value => value.type.startsWith('image/'));
        if (!file) return;
        event.preventDefault();
        try {
            const large = file.size > maxBytes;
            await reference.invokeMethodAsync('PasteImageBytes', large ? null : await bytesOf(file, maxBytes));
        } catch (error) { console.error('Paste image', error); }
    };
    const copy = event => {
        if (!ours(event) || String(getSelection())) return;
        event.preventDefault();
        reference.invokeMethodAsync('CopySelectedImage').catch(error => console.error('Copy image', error));
    };
    document.addEventListener('paste', paste);
    document.addEventListener('copy', copy);
    return { dispose() { document.removeEventListener('paste', paste); document.removeEventListener('copy', copy); } };
}
