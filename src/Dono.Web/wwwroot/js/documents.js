window.bloodMatchDocuments = {
    prepareSelectedFile: async function (inputElement, maxDimension, quality) {
        const maxBytes = 5 * 1024 * 1024;
        if (!inputElement || !inputElement.files || inputElement.files.length === 0) {
            return { ok: false, errorMessage: "No file selected." };
        }

        const file = inputElement.files[0];
        const nameLower = (file.name || "").toLowerCase();

        if (file.type === "application/pdf" || nameLower.endsWith(".pdf")) {
            if (file.size > maxBytes) {
                return {
                    ok: false,
                    isPdf: true,
                    fileName: file.name,
                    originalSize: file.size,
                    errorMessage: "PDF exceeds the 5 MB limit."
                };
            }

            const buffer = await file.arrayBuffer();
            const base64 = this._arrayBufferToBase64(buffer);
            return {
                ok: true,
                isPdf: true,
                fileName: file.name,
                contentType: "application/pdf",
                base64Data: base64,
                previewDataUrl: null,
                originalSize: file.size,
                processedSize: file.size
            };
        }

        const allowedImages = ["image/jpeg", "image/png", "image/webp"];
        const hasAllowedImageExt = /\.(jpe?g|png|webp)$/i.test(nameLower);
        if (!allowedImages.includes(file.type) && !hasAllowedImageExt) {
            return {
                ok: false,
                isPdf: false,
                fileName: file.name,
                originalSize: file.size,
                errorMessage: "Only JPEG, PNG, WebP, or PDF files are supported."
            };
        }

        try {
            const bitmap = await createImageBitmap(file);
            let width = bitmap.width;
            let height = bitmap.height;

            if (width > maxDimension || height > maxDimension) {
                const scale = maxDimension / Math.max(width, height);
                width = Math.max(1, Math.round(width * scale));
                height = Math.max(1, Math.round(height * scale));
            }

            const canvas = document.createElement("canvas");
            canvas.width = width;
            canvas.height = height;

            const ctx = canvas.getContext("2d");
            ctx.fillStyle = "#ffffff";
            ctx.fillRect(0, 0, width, height);
            ctx.drawImage(bitmap, 0, 0, width, height);
            bitmap.close();

            const targetMime = file.type === "image/webp" ? "image/webp" : "image/jpeg";
            const targetExt = targetMime === "image/webp" ? ".webp" : ".jpg";

            let blob = await new Promise(resolve => canvas.toBlob(resolve, targetMime, quality));
            if (!blob || blob.size > maxBytes) {
                blob = await new Promise(resolve => canvas.toBlob(resolve, "image/jpeg", 0.72));
            }

            if (!blob || blob.size > maxBytes) {
                return {
                    ok: false,
                    isPdf: false,
                    fileName: file.name,
                    originalSize: file.size,
                    errorMessage: "Compressed image is still larger than 5 MB. Please use a smaller image."
                };
            }

            const buffer = await blob.arrayBuffer();
            const base64 = this._arrayBufferToBase64(buffer);
            const cleanName = (file.name || "request-form").replace(/\.[^.]+$/, "") + targetExt;

            return {
                ok: true,
                isPdf: false,
                fileName: cleanName,
                contentType: blob.type || targetMime,
                base64Data: base64,
                previewDataUrl: "data:" + (blob.type || targetMime) + ";base64," + base64,
                originalSize: file.size,
                processedSize: blob.size
            };
        } catch (err) {
            return {
                ok: false,
                isPdf: false,
                fileName: file.name,
                originalSize: file.size,
                errorMessage: "Unable to read the selected image file."
            };
        }
    },

    _arrayBufferToBase64: function (buffer) {
        const bytes = new Uint8Array(buffer);
        const chunkSize = 0x8000;
        let binary = "";
        for (let i = 0; i < bytes.length; i += chunkSize) {
            binary += String.fromCharCode.apply(null, bytes.subarray(i, i + chunkSize));
        }
        return btoa(binary);
    }
};
