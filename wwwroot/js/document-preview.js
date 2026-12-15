(() => {
    let objectUrl = null;

    function clearPreview(container) {
        if (objectUrl) {
            URL.revokeObjectURL(objectUrl);
            objectUrl = null;
        }
        container.replaceChildren();
    }

    function showMessage(container, message) {
        const element = document.createElement('div');
        element.className = 'document-preview-message';
        element.textContent = message;
        container.append(element);
    }

    function previewImage(container, bytes, contentType) {
        objectUrl = URL.createObjectURL(new Blob([bytes], { type: contentType }));
        const image = document.createElement('img');
        image.className = 'document-preview-image';
        image.src = objectUrl;
        image.alt = 'Belge görseli';
        container.append(image);
    }

    function previewPdf(container, bytes) {
        objectUrl = URL.createObjectURL(new Blob([bytes], { type: 'application/pdf' }));
        const frame = document.createElement('iframe');
        frame.className = 'document-preview-pdf';
        frame.src = objectUrl;
        frame.title = 'PDF önizleme';
        container.append(frame);
    }

    function isSafeDocxHref(rawHref) {
        if (!rawHref) return false;
        const trimmed = rawHref.trim();
        if (trimmed.startsWith('#')) return true;
        try {
            const parsed = new URL(trimmed);
            return parsed.protocol === 'https:' || parsed.protocol === 'http:' || parsed.protocol === 'mailto:';
        } catch {
            return false;
        }
    }

    function blobToDataUrl(blob) {
        return new Promise((resolve, reject) => {
            const reader = new FileReader();
            reader.onload = () => resolve(String(reader.result || ''));
            reader.onerror = () => reject(new Error('Görsel okunamadı.'));
            reader.readAsDataURL(blob);
        });
    }

    async function inlineAndRevokeBlobImages(root) {
        const images = Array.from(root.querySelectorAll('img[src^="blob:"]'));
        await Promise.all(images.map(async img => {
            const blobUrl = img.getAttribute('src');
            if (!blobUrl) return;
            try {
                const resp = await fetch(blobUrl);
                const blob = await resp.blob();
                if (blob.type.startsWith('image/')) {
                    img.setAttribute('src', await blobToDataUrl(blob));
                } else {
                    img.removeAttribute('src');
                }
            } catch {
                img.removeAttribute('src');
            } finally {
                URL.revokeObjectURL(blobUrl);
            }
        }));
    }

    function sanitizeDocxTree(root) {
        root.querySelectorAll('script, iframe, frame, frameset, object, embed, applet, form, meta, base, link')
            .forEach(node => node.remove());

        root.querySelectorAll('*').forEach(el => {
            for (const attr of Array.from(el.attributes)) {
                const name = attr.name.toLowerCase();
                if (name.startsWith('on') || name === 'srcdoc') {
                    el.removeAttribute(attr.name);
                } else if (name === 'href' || name === 'xlink:href') {
                    if (!isSafeDocxHref(attr.value)) {
                        el.removeAttribute(attr.name);
                    } else if (!attr.value.trim().startsWith('#')) {
                        el.setAttribute('rel', 'noopener noreferrer');
                        el.setAttribute('target', '_blank');
                    }
                } else if (name === 'src') {
                    if (!attr.value.startsWith('data:image/')) {
                        el.removeAttribute(attr.name);
                    }
                }
            }
        });
    }

    async function previewDocx(container, bytes) {
        if (!window.docx) throw new Error('DOCX önizleme bileşeni yüklenemedi.');

        const bodyScratch = document.createElement('div');
        const styleScratch = document.createElement('div');

        await window.docx.renderAsync(bytes, bodyScratch, styleScratch, {
            inWrapper: true,
            breakPages: true,
            renderAltChunks: false
        });

        await inlineAndRevokeBlobImages(bodyScratch);
        sanitizeDocxTree(bodyScratch);
        sanitizeDocxTree(styleScratch);

        const stylesHtml = Array.from(styleScratch.querySelectorAll('style'))
            .map(s => `<style>${s.textContent || ''}</style>`)
            .join('\n');

        const frame = document.createElement('iframe');
        frame.className = 'document-preview-docx';
        // sandbox="" (hiçbir izin yok): opak origin, script ve üst sayfa erişimi tarayıcı düzeyinde kapalıdır.
        frame.setAttribute('sandbox', '');
        frame.setAttribute('referrerpolicy', 'no-referrer');
        frame.title = 'DOCX önizleme';
        frame.srcdoc = `<!doctype html><html lang="tr"><head><meta charset="utf-8">` +
            `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'; font-src data:;">` +
            `<style>html,body{margin:0;padding:0;background:#e2e8f0;font-family:system-ui,sans-serif;}` +
            `.docx-wrapper{background:#e2e8f0;padding:16px 0;}` +
            `.docx-wrapper>section.docx{margin:0 auto 16px;box-shadow:0 1px 4px rgba(15,23,42,.18);}</style>` +
            `${stylesHtml}</head><body>${bodyScratch.innerHTML}</body></html>`;

        container.append(frame);
    }

    function previewWorkbook(container, bytes) {
        const workbook = XLSX.read(bytes);
        const tabs = document.createElement('div');
        tabs.className = 'document-preview-sheet-tabs';
        const tableHost = document.createElement('div');

        const renderSheet = (name, button) => {
            tabs.querySelectorAll('button').forEach(item => item.classList.remove('active'));
            button.classList.add('active');
            tableHost.replaceChildren();
            const table = document.createElement('table');
            table.className = 'document-preview-table';
            const rows = XLSX.utils.sheet_to_json(workbook.Sheets[name], { header: 1, raw: false, defval: '' });
            rows.forEach(row => {
                const tr = document.createElement('tr');
                row.forEach(value => {
                    const td = document.createElement('td');
                    td.textContent = String(value);
                    tr.append(td);
                });
                table.append(tr);
            });
            tableHost.append(table);
        };

        workbook.SheetNames.forEach((name, index) => {
            const button = document.createElement('button');
            button.type = 'button';
            button.textContent = name;
            button.addEventListener('click', () => renderSheet(name, button));
            tabs.append(button);
            if (index === 0) renderSheet(name, button);
        });

        container.append(tabs, tableHost);
    }

    async function render(button) {
        const container = document.getElementById('documentPreview');
        if (!container) return;

        document.querySelectorAll('[data-document-preview]').forEach(item => item.classList.remove('btn-primary'));
        button.classList.add('btn-primary');
        clearPreview(container);
        showMessage(container, 'Dosya yükleniyor...');

        try {
            const response = await fetch(button.dataset.previewUrl, { credentials: 'same-origin' });
            if (!response.ok) throw new Error('Dosya okunamadı.');
            const bytes = await response.arrayBuffer();
            const contentType = (button.dataset.contentType || '').toLowerCase();
            clearPreview(container);

            if (contentType === 'application/pdf') previewPdf(container, bytes);
            else if (contentType.startsWith('image/')) previewImage(container, bytes, contentType);
            else if (contentType === 'application/vnd.openxmlformats-officedocument.wordprocessingml.document') {
                await previewDocx(container, bytes);
            } else if (contentType === 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' ||
                       contentType === 'application/vnd.ms-excel' ||
                       contentType === 'text/csv' || contentType === 'application/csv') {
                if (!window.XLSX) throw new Error('Excel önizleme bileşeni yüklenemedi.');
                previewWorkbook(container, bytes);
            } else if (contentType === 'text/plain') {
                const text = document.createElement('pre');
                text.className = 'document-preview-text';
                text.textContent = new TextDecoder().decode(bytes);
                container.append(text);
            } else {
                showMessage(container, 'Bu dosya türü tarayıcıda önizlenemiyor. Dosyayı indirebilirsiniz.');
            }
        } catch (error) {
            clearPreview(container);
            showMessage(container, error instanceof Error ? error.message : 'Dosya önizlenemedi.');
        }
    }

    document.querySelectorAll('[data-document-preview]').forEach(button => {
        button.addEventListener('click', () => render(button));
    });
})();
