(() => {
    "use strict";

    // Khi tải tệp đạt 100%, máy chủ tiếp tục kiểm tra và chuyển mã âm thanh.
    // Thiếu API cần thiết thì trình duyệt vẫn gửi form theo cách thông thường.
    if (!window.XMLHttpRequest || !window.FormData || !window.fetch || !window.AbortController) return;

    document.querySelectorAll("form[data-upload-form]").forEach((form) => {
        const submit = form.querySelector('button[type="submit"]');
        const panel = form.querySelector("[data-upload-progress]");
        const phase = form.querySelector("[data-upload-phase]");
        const number = form.querySelector("[data-upload-number]");
        const meter = form.querySelector("[data-upload-meter]");
        const message = form.querySelector("[data-upload-message]");
        const errors = form.querySelector("[data-upload-errors]");
        const cancel = form.querySelector("[data-upload-cancel]");
        const originalButton = submit.innerHTML;
        let current = null;

        // Chỉ hiện phần trăm khi đo được. Các bước như đọc tệp hoặc lưu bài hiển thị trạng thái đang xử lý.
        function showProgress(title, detail, percent) {
            panel.hidden = false;
            phase.textContent = title;
            message.textContent = detail;
            if (typeof percent === "number" && Number.isFinite(percent)) {
                const value = Math.max(0, Math.min(100, Math.round(percent)));
                meter.value = value;
                number.textContent = `${value}%`;
            } else {
                meter.removeAttribute("value");
                number.textContent = "";
            }
        }

        // Kết thúc lượt hiện tại, dọn bộ hẹn giờ và mở lại nút gửi.
        function stop(run) {
            run.finished = true;
            clearTimeout(run.pollTimer);
            clearTimeout(run.deadlineTimer);
            run.startController.abort();
            if (run.pollController) run.pollController.abort();
            if (current === run) current = null;
            form.removeAttribute("aria-busy");
            submit.disabled = false;
            submit.innerHTML = run.restoreButton || originalButton;
            cancel.hidden = true;
        }

        function fail(run, detail, fields) {
            if (run.finished) return;
            stop(run);
            if (run.xhr && run.xhr.readyState !== XMLHttpRequest.DONE) run.xhr.abort();
            // Gửi yêu cầu hủy riêng để máy chủ cũng dừng xử lý nếu lượt tải còn hoạt động.
            if (run.uploadId && !run.serverCompleted) {
                const token = form.querySelector('input[name="__RequestVerificationToken"]').value;
                fetch(`/UploadProgress/Cancel/${encodeURIComponent(run.uploadId)}`, {
                    method: "POST", credentials: "same-origin", keepalive: true,
                    body: new URLSearchParams({ __RequestVerificationToken: token }),
                }).catch(() => {});
            }
            panel.hidden = true;
            errors.replaceChildren();
            const list = document.createElement("ul");
            // Hiện lỗi chung và gắn lỗi vào từng trường theo tên máy chủ trả về.
            const items = Array.isArray(fields) && fields.length ? fields : [{ message: detail }];
            items.forEach((item) => {
                const text = typeof item.message === "string" ? item.message : detail;
                const line = document.createElement("li");
                line.textContent = text;
                list.appendChild(line);
                if (item.field) {
                    form.querySelectorAll("[data-valmsg-for]").forEach((span) => {
                        if (span.dataset.valmsgFor === item.field) {
                            span.textContent = text;
                            span.classList.add("field-validation-error");
                        }
                    });
                }
            });
            errors.appendChild(list);
            errors.hidden = false;
            errors.focus({ preventScroll: true });
            errors.scrollIntoView({ block: "center", behavior: "smooth" });
        }

        function clearErrors() {
            errors.hidden = true;
            errors.replaceChildren();
            form.querySelectorAll("[data-valmsg-for]").forEach((span) => {
                span.textContent = "";
                span.classList.remove("field-validation-error");
            });
            form.querySelectorAll(".input-validation-error").forEach((input) => input.classList.remove("input-validation-error"));
            const summary = form.querySelector(".validation-summary-errors");
            if (summary) {
                summary.replaceChildren();
                summary.classList.remove("validation-summary-errors");
            }
        }

        // Đổi nhãn theo giai đoạn máy chủ báo. Chuyển mã dừng ở 99% trước khi bài được lưu xong.
        function processing(run, status) {
            const detail = typeof status.message === "string" && status.message
                ? status.message : "Tệp đã tải lên xong. Máy chủ đang xử lý bản nhạc.";
            switch (status.phase) {
                case "failed":
                case "cancelled":
                    fail(run, detail);
                    return;
                case "encoding":
                    showProgress("Đang chuyển mã MP3", detail, typeof status.percent === "number" ? Math.min(99, status.percent) : null);
                    break;
                case "cover":
                    showProgress("Đang chuẩn bị ảnh bìa", detail);
                    break;
                case "saving":
                    showProgress("Đang lưu bài chờ duyệt", detail);
                    break;
                case "completed":
                    run.serverCompleted = true;
                    showProgress("Đã xử lý xong", "Đang mở hồ sơ bài hát.", 100);
                    cancel.hidden = true;
                    break;
                default:
                    showProgress("Đang kiểm tra bản nhạc", detail);
            }
        }

        // Đọc tiến độ định kỳ của lượt hiện tại. Mỗi lần đọc có thời gian chờ riêng.
        async function poll(run) {
            if (run.finished || current !== run) return;
            run.pollController = new AbortController();
            const timeout = setTimeout(() => run.pollController.abort(), 10000);
            try {
                const response = await fetch(`${form.dataset.progressStatus}/${encodeURIComponent(run.uploadId)}`, {
                    credentials: "same-origin", cache: "no-store", headers: { Accept: "application/json" },
                    signal: run.pollController.signal,
                });
                if (run.finished) return;
                if (response.status === 401 || response.status === 403 || response.redirected) {
                    fail(run, "Phiên đăng nhập đã hết hoặc không còn quyền tải nhạc. Hãy đăng nhập lại và kiểm tra danh mục trước khi gửi tiếp.");
                    return;
                }
                if (response.status === 404) {
                    fail(run, "Không còn tìm thấy phiên xử lý này. Hãy kiểm tra danh mục bài đã gửi trước khi thử lại.");
                    return;
                }
                if (!response.ok) throw new Error("Progress temporarily unavailable");
                const status = await response.json();
                if (!run.finished) processing(run, status);
            } catch (_) {
                if (!run.finished) message.textContent = "Tệp đã tải lên xong. Đang chờ cập nhật tiến độ từ máy chủ…";
            } finally {
                clearTimeout(timeout);
                if (!run.finished && !run.serverCompleted) run.pollTimer = setTimeout(() => poll(run), 750);
            }
        }

        cancel.addEventListener("click", () => {
            if (current) fail(current, "Đã yêu cầu dừng tải và xử lý. Hãy kiểm tra danh mục bài đã gửi trước khi thử lại.");
        });

        // Quản lý danh sách nhiều nghệ sĩ (Nghệ sĩ chính & Góp giọng feat.) giống Spotify / DistroKid.
        const artistEditor = form.querySelector("[data-artist-editor]");
        const artistValue = form.querySelector("[data-artist-value]");
        const syncArtists = () => {
            if (!artistEditor || !artistValue) return;
            const rows = Array.from(artistEditor.querySelectorAll("[data-artist-row]"));
            const seen = new Set();
            const primary = [];
            const featured = [];

            rows.forEach((row, index) => {
                const nameInput = row.querySelector("[data-artist-name]");
                const roleEl = row.querySelector("[data-artist-role]");
                const name = (nameInput?.value || "").replace(/[,;]+/g, " ").trim();
                if (!name) return;
                const key = name.toLowerCase();
                if (seen.has(key)) return;
                seen.add(key);
                const isFeatured = index > 0 && roleEl?.value === "featured";
                if (isFeatured) featured.push(name);
                else primary.push(name);
            });

            const formatted = primary.length === 0
                ? ""
                : featured.length === 0
                    ? primary.join(", ")
                    : `${primary.join(", ")} feat. ${featured.join(", ")}`;
            artistValue.value = formatted;

            const preview = artistEditor.querySelector("[data-artist-preview]");
            if (preview) {
                if (primary.length + featured.length >= 2) {
                    preview.textContent = `Hiển thị trên bài hát: ${formatted}`;
                    preview.hidden = false;
                } else {
                    preview.hidden = true;
                    preview.textContent = "";
                }
            }
            const addBtn = form.querySelector("[data-artist-add]");
            if (addBtn) addBtn.disabled = rows.length >= 6;
        };

        if (artistEditor && artistValue) {
            const rowsBox = artistEditor.querySelector("[data-artist-rows]");
            const addBtn = form.querySelector("[data-artist-add]");

            const createArtistRow = () => {
                const row = document.createElement("div");
                row.className = "artist-row";
                row.dataset.artistRow = "";

                const input = document.createElement("input");
                input.type = "text";
                input.className = "form-control";
                input.maxLength = 60;
                input.placeholder = "Nhập tên nghệ sĩ hợp tác";
                input.dataset.artistName = "";

                const select = document.createElement("select");
                select.className = "form-select artist-role-select";
                select.setAttribute("aria-label", "Vai trò nghệ sĩ");
                select.dataset.artistRole = "";
                select.innerHTML = '<option value="primary">Nghệ sĩ chính</option><option value="featured">Góp giọng (feat.)</option>';

                const remove = document.createElement("button");
                remove.type = "button";
                remove.className = "artist-remove-btn";
                remove.setAttribute("aria-label", "Xóa nghệ sĩ này");
                remove.title = "Xóa";
                remove.textContent = "×";
                remove.dataset.artistRemove = "";

                row.append(input, select, remove);
                return { row, input };
            };

            addBtn?.addEventListener("click", () => {
                const count = rowsBox.querySelectorAll("[data-artist-row]").length;
                if (count >= 6) return;
                const { row, input } = createArtistRow();
                rowsBox.appendChild(row);
                syncArtists();
                input.focus();
            });

            rowsBox.addEventListener("input", syncArtists);
            rowsBox.addEventListener("change", syncArtists);
            rowsBox.addEventListener("click", (event) => {
                const removeBtn = event.target.closest("[data-artist-remove]");
                if (!removeBtn) return;
                removeBtn.closest("[data-artist-row]")?.remove();
                syncArtists();
            });
            syncArtists();
        }

        // Chuyển đổi Đĩa đơn (Single) <-> Album / EP và quản lý danh sách bài hát trong Album.
        const modeRadios = Array.from(form.querySelectorAll("[data-release-mode]"));
        const singleSections = Array.from(form.querySelectorAll("[data-single-only]"));
        const albumSections = Array.from(form.querySelectorAll("[data-album-only]"));
        const albumTitleInput = form.querySelector("[data-album-title]");
        const albumTrackList = form.querySelector("[data-album-tracks]");
        const addTrackBtn = form.querySelector("[data-album-add-track]");
        const batchFilesInput = form.querySelector("[data-album-batch-files]");
        const submitLabel = form.querySelector("[data-submit-label]");
        const maxTracks = Number(form.dataset.maxTracks) || 10;
        const sourcePrefix = form.dataset.sourcePrefix || "SRC";
        const yearCode = form.dataset.yearCode || "26";

        const isAlbumMode = () => form.querySelector('[data-release-mode="album"]')?.checked === true;

        const cleanTitleFromFile = (fileName) => fileName
            .replace(/\.[^.]+$/, "")
            .replace(/^\d{1,2}\s*[-._)]\s*/, "")
            .replace(/[_]+/g, " ")
            .trim();

        const reindexAlbumTracks = () => {
            if (!albumTrackList) return;
            const albumActive = isAlbumMode();
            const cards = Array.from(albumTrackList.querySelectorAll("[data-album-track]"));
            cards.forEach((card, index) => {
                const badge = card.querySelector("[data-track-number]");
                if (badge) badge.textContent = `Bài ${index + 1}`;
                const removeBtn = card.querySelector("[data-album-remove-track]");
                if (removeBtn) removeBtn.hidden = cards.length <= 2;

                card.querySelectorAll("[data-track-field]").forEach((input) => {
                    const prop = input.dataset.trackField;
                    input.name = `Tracks[${index}].${prop}`;
                    if (prop === "ExternalRecordingCode") {
                        input.placeholder = `VD: VN-${sourcePrefix}-${yearCode}-${String(index + 1).padStart(5, "0")}`;
                    }
                    if (input.hasAttribute("data-album-required")) {
                        input.required = albumActive;
                    }
                });
                card.querySelectorAll("[data-valmsg-for]").forEach((span) => {
                    const match = span.dataset.valmsgFor?.match(/\.([^.]+)$/);
                    if (match) span.dataset.valmsgFor = `Tracks[${index}].${match[1]}`;
                });
            });
            if (addTrackBtn) addTrackBtn.disabled = cards.length >= maxTracks;
        };

        const createAlbumTrackCard = (index, presetTitle = "") => {
            const card = document.createElement("div");
            card.className = "album-track-card";
            card.dataset.albumTrack = "";
            const num = String(index + 1).padStart(5, "0");
            card.innerHTML = `
                <div class="album-track-top">
                    <span class="album-track-badge" data-track-number>Bài ${index + 1}</span>
                    <input type="text" class="form-control" name="Tracks[${index}].Title" minlength="2" maxlength="160"
                           placeholder="Tên bài hát..." data-track-field="Title" data-album-required />
                    <button type="button" class="artist-remove-btn" aria-label="Xóa bài hát này" title="Xóa bài" data-album-remove-track>×</button>
                </div>
                <span class="field-validation" data-valmsg-for="Tracks[${index}].Title"></span>
                <div class="album-track-files">
                    <div class="field mb-0">
                        <label>Tệp FLAC gốc</label>
                        <input type="file" class="form-control" name="Tracks[${index}].FlacFile" accept=".flac,audio/flac" data-track-field="FlacFile" data-album-required />
                        <span class="field-validation" data-valmsg-for="Tracks[${index}].FlacFile"></span>
                    </div>
                    <div class="field mb-0">
                        <label>Lời đồng bộ (.lrc) <span class="optional-label">· Tùy chọn</span></label>
                        <input type="file" class="form-control" name="Tracks[${index}].LyricsFile" accept=".lrc,.txt,text/plain" data-track-field="LyricsFile" />
                        <span class="field-validation" data-valmsg-for="Tracks[${index}].LyricsFile"></span>
                    </div>
                </div>
                <div class="track-detect-row" data-track-detect hidden></div>
                <details class="track-extra-box">
                    <summary>Nghệ sĩ riêng cho bài này (tùy chọn)</summary>
                    <div class="field mb-0">
                        <label>Nghệ sĩ riêng <span class="optional-label">· Để trống dùng nghệ sĩ Album</span></label>
                        <input type="text" class="form-control" name="Tracks[${index}].Artist" maxlength="120" placeholder="Nhập nghệ sĩ riêng cho bài này" data-track-field="Artist" />
                        <span class="field-validation" data-valmsg-for="Tracks[${index}].Artist"></span>
                    </div>
                </details>`;
            if (presetTitle) card.querySelector('[data-track-field="Title"]').value = presetTitle;
            return card;
        };

        const syncReleaseMode = () => {
            const albumActive = isAlbumMode();
            singleSections.forEach(el => { el.hidden = albumActive; });
            albumSections.forEach(el => { el.hidden = !albumActive; });
            form.querySelectorAll("[data-single-required]").forEach(input => { input.required = !albumActive; });
            if (albumTitleInput) albumTitleInput.required = albumActive;
            if (submitLabel) submitLabel.textContent = albumActive ? "Xử lý Album và gửi xét duyệt" : "Xử lý nhạc và gửi xét duyệt";
            reindexAlbumTracks();
        };

        if (modeRadios.length) {
            modeRadios.forEach(radio => radio.addEventListener("change", syncReleaseMode));
            addTrackBtn?.addEventListener("click", () => {
                if (!albumTrackList) return;
                const count = albumTrackList.querySelectorAll("[data-album-track]").length;
                if (count >= maxTracks) return;
                const card = createAlbumTrackCard(count);
                albumTrackList.appendChild(card);
                reindexAlbumTracks();
                card.querySelector('[data-track-field="Title"]')?.focus();
            });
            albumTrackList?.addEventListener("click", (event) => {
                const btn = event.target.closest("[data-album-remove-track]");
                if (!btn) return;
                const cards = albumTrackList.querySelectorAll("[data-album-track]");
                if (cards.length <= 2) return;
                btn.closest("[data-album-track]")?.remove();
                reindexAlbumTracks();
            });
            // Chọn nhiều tệp FLAC cùng lúc để tự điền nhanh danh sách bài hát trong Album.
            batchFilesInput?.addEventListener("change", () => {
                const selected = Array.from(batchFilesInput.files || []).slice(0, maxTracks);
                if (!selected.length || !albumTrackList || !window.DataTransfer) return;
                const existingCards = Array.from(albumTrackList.querySelectorAll("[data-album-track]"));
                const allEmpty = existingCards.every(card =>
                    !card.querySelector('[data-track-field="Title"]')?.value.trim()
                    && !card.querySelector('[data-track-field="FlacFile"]')?.files?.length);
                if (allEmpty) albumTrackList.replaceChildren();

                selected.forEach((file) => {
                    const count = albumTrackList.querySelectorAll("[data-album-track]").length;
                    if (count >= maxTracks) return;
                    const card = createAlbumTrackCard(count, cleanTitleFromFile(file.name));
                    const fileInput = card.querySelector('[data-track-field="FlacFile"]');
                    const dt = new DataTransfer();
                    dt.items.add(file);
                    fileInput.files = dt.files;
                    albumTrackList.appendChild(card);
                });
                while (albumTrackList.querySelectorAll("[data-album-track]").length < 2) {
                    albumTrackList.appendChild(createAlbumTrackCard(albumTrackList.querySelectorAll("[data-album-track]").length));
                }
                batchFilesInput.value = "";
                reindexAlbumTracks();
                albumTrackList.querySelectorAll("[data-album-track]").forEach((card) => inspectAlbumCard(card));
            });
            syncReleaseMode();
        }

        // Đọc nhanh phần metadata đầu tệp FLAC ngay trên trình duyệt để báo ảnh bìa & lời nhúng trước khi bấm gửi.
        const utf8Decoder = new TextDecoder("utf-8", { fatal: false });
        const lrcStampPattern = /\[\d{1,3}:\d{2}(?:[.:]\d{1,3})?\]/;
        const isLyricsKey = (key) => /^(?:SYNCED_?LYRICS|UNSYNCED\s?LYRICS|LYRICS?|USLT)/i.test(key);
        const cleanLyricsText = (value) => {
            let text = (value || "").replace(/\0/g, "").trim();
            if (text.length > 5 && text[3] === "|" && text[4] === "|" && /^[a-z]{3}/i.test(text)) {
                text = text.slice(5).trim();
            }
            return text;
        };

        async function inspectFlacFile(file) {
            const empty = { hasCover: false, coverBlob: null, hasLyrics: false, syncedLyrics: false, lyricsText: "", lyricsLines: 0 };
            if (!file || file.size < 8) return empty;
            try {
                const magic = new Uint8Array(await file.slice(0, 4).arrayBuffer());
                if (magic[0] !== 0x66 || magic[1] !== 0x4c || magic[2] !== 0x61 || magic[3] !== 0x43) return empty;

                let offset = 4;
                let frontCover = null;
                let fallbackCover = null;
                let bestSynced = null;
                let bestPlain = null;
                const maxScanBytes = Math.min(file.size, 40 * 1024 * 1024);

                while (offset + 4 <= maxScanBytes) {
                    const hdr = new Uint8Array(await file.slice(offset, offset + 4).arrayBuffer());
                    offset += 4;
                    const last = (hdr[0] & 0x80) !== 0;
                    const kind = hdr[0] & 0x7f;
                    const len = (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];
                    if (len < 0 || offset + len > file.size) break;

                    if (kind === 4 && len >= 8 && len <= 2 * 1024 * 1024) {
                        const buf = await file.slice(offset, offset + len).arrayBuffer();
                        const view = new DataView(buf);
                        const bytes = new Uint8Array(buf);
                        let pos = 0;
                        const vendorLen = view.getUint32(pos, true);
                        pos += 4 + vendorLen;
                        if (pos + 4 <= bytes.length) {
                            const count = Math.min(view.getUint32(pos, true), 4096);
                            pos += 4;
                            for (let i = 0; i < count && pos + 4 <= bytes.length; i++) {
                                const entryLen = view.getUint32(pos, true);
                                pos += 4;
                                if (pos + entryLen > bytes.length) break;
                                const entry = bytes.subarray(pos, pos + entryLen);
                                pos += entryLen;
                                if (entry.length > 262144) continue;
                                const eq = entry.indexOf(0x3d);
                                if (eq <= 0) continue;
                                const key = utf8Decoder.decode(entry.subarray(0, eq)).trim().toUpperCase();
                                if (!isLyricsKey(key)) continue;
                                const text = cleanLyricsText(utf8Decoder.decode(entry.subarray(eq + 1)));
                                if (!text) continue;
                                if (lrcStampPattern.test(text)) {
                                    if (!bestSynced || key.includes("SYNCED")) bestSynced = text;
                                } else if (!bestPlain) {
                                    bestPlain = text;
                                }
                            }
                        }
                    } else if (kind === 6 && len >= 32 && len <= 37 * 1024 * 1024 && !frontCover) {
                        const buf = await file.slice(offset, offset + len).arrayBuffer();
                        const view = new DataView(buf);
                        const bytes = new Uint8Array(buf);
                        let pos = 0;
                        const picType = view.getUint32(pos, false); pos += 4;
                        const mimeLen = view.getUint32(pos, false); pos += 4 + mimeLen;
                        if (pos + 4 <= bytes.length) {
                            const descLen = view.getUint32(pos, false); pos += 4 + descLen + 16;
                            if (pos + 4 <= bytes.length) {
                                const dataLen = view.getUint32(pos, false); pos += 4;
                                if (dataLen >= 45 && pos + dataLen <= bytes.length) {
                                    const img = bytes.subarray(pos, pos + dataLen);
                                    const isPng = img[0] === 0x89 && img[1] === 0x50 && img[2] === 0x4e && img[3] === 0x47;
                                    const isJpg = img[0] === 0xff && img[1] === 0xd8 && img[2] === 0xff;
                                    if (isPng || isJpg) {
                                        const blob = new Blob([img], { type: isPng ? "image/png" : "image/jpeg" });
                                        if (picType === 3) frontCover = blob;
                                        else if (!fallbackCover) fallbackCover = blob;
                                    }
                                }
                            }
                        }
                    }

                    offset += len;
                    if (last) break;
                }

                const coverBlob = frontCover || fallbackCover;
                const lyricsText = bestSynced || bestPlain || "";
                const lyricsLines = lyricsText ? lyricsText.split(/\r?\n/).filter(l => l.trim().length > 0).length : 0;
                return {
                    hasCover: Boolean(coverBlob),
                    coverBlob,
                    hasLyrics: Boolean(lyricsText),
                    syncedLyrics: Boolean(bestSynced),
                    lyricsText,
                    lyricsLines
                };
            } catch {
                return empty;
            }
        }

        const coverInput = form.querySelector("[data-cover-input]");
        const coverDetect = form.querySelector("[data-cover-detect]");
        const coverPreview = form.querySelector("[data-cover-preview]");
        const coverDetectTitle = form.querySelector("[data-cover-detect-title]");
        const coverDetectNote = form.querySelector("[data-cover-detect-note]");

        const singleFlacInput = form.querySelector("[data-single-flac]");
        const singleLyricsInput = form.querySelector("[data-single-lyrics]");
        const lyricsDetect = form.querySelector("[data-lyrics-detect]");
        const lyricsDetectTitle = form.querySelector("[data-lyrics-detect-title]");
        const lyricsDetectNote = form.querySelector("[data-lyrics-detect-note]");
        const lyricsPreviewWrap = form.querySelector("[data-lyrics-preview-wrap]");
        const lyricsPreview = form.querySelector("[data-lyrics-preview]");

        let coverObjectUrl = null;
        let singleFlacMeta = null;

        const setCoverPreviewUrl = (blob) => {
            if (coverObjectUrl) {
                URL.revokeObjectURL(coverObjectUrl);
                coverObjectUrl = null;
            }
            if (!coverPreview) return;
            if (blob) {
                coverObjectUrl = URL.createObjectURL(blob);
                coverPreview.src = coverObjectUrl;
                coverPreview.hidden = false;
            } else {
                coverPreview.removeAttribute("src");
                coverPreview.hidden = true;
            }
        };

        const renderCoverDetect = () => {
            if (!coverDetect) return;
            const picked = coverInput?.files?.[0];
            if (picked) {
                coverDetect.hidden = false;
                coverDetect.classList.add("is-found");
                coverDetectTitle.textContent = `Đang dùng ảnh bìa bạn chọn: ${picked.name}`;
                coverDetectNote.textContent = "Ảnh này sẽ được ưu tiên sử dụng cho bản phát hành.";
                setCoverPreviewUrl(picked);
                return;
            }
            if (singleFlacMeta?.hasCover) {
                coverDetect.hidden = false;
                coverDetect.classList.add("is-found");
                coverDetectTitle.textContent = "Đã tìm thấy ảnh bìa có sẵn trong tệp FLAC";
                coverDetectNote.textContent = "";
                setCoverPreviewUrl(singleFlacMeta.coverBlob);
                return;
            }
            if (singleFlacMeta) {
                coverDetect.hidden = false;
                coverDetect.classList.remove("is-found");
                coverDetectTitle.textContent = "Tệp FLAC chưa có ảnh bìa nhúng";
                coverDetectNote.textContent = "Bạn có thể chọn ảnh bìa riêng hoặc để trống để dùng ảnh mặc định.";
                setCoverPreviewUrl(null);
                return;
            }
            coverDetect.hidden = true;
            setCoverPreviewUrl(null);
        };

        const renderLyricsDetect = async () => {
            if (!lyricsDetect) return;
            const picked = singleLyricsInput?.files?.[0];
            if (picked) {
                let text = "";
                try { text = await picked.text(); } catch { /* ignore */ }
                const synced = lrcStampPattern.test(text);
                const lines = text.split(/\r?\n/).filter(l => l.trim().length > 0).length;
                lyricsDetect.hidden = false;
                lyricsDetect.classList.add("is-found");
                lyricsDetectTitle.textContent = `Đang dùng tệp lời bạn chọn: ${picked.name}`;
                lyricsDetectNote.textContent = synced
                    ? `Đã nhận lời đồng bộ chuẩn LRC (${lines} dòng).`
                    : `Đã nhận lời bài hát dạng tĩnh (${lines} dòng).`;
                if (lyricsPreview && lyricsPreviewWrap) {
                    lyricsPreview.textContent = text.slice(0, 2000);
                    lyricsPreviewWrap.hidden = !text.trim();
                }
                return;
            }
            if (singleFlacMeta?.hasLyrics) {
                lyricsDetect.hidden = false;
                lyricsDetect.classList.add("is-found");
                lyricsDetectTitle.textContent = singleFlacMeta.syncedLyrics
                    ? `Đã tìm thấy lời đồng bộ (LRC) sẵn trong tệp FLAC (${singleFlacMeta.lyricsLines} dòng)`
                    : `Đã tìm thấy lời bài hát sẵn trong tệp FLAC (${singleFlacMeta.lyricsLines} dòng)`;
                lyricsDetectNote.textContent = "Bạn không cần tải thêm tệp .lrc — hệ thống sẽ tự tách lời này khi gửi bài.";
                if (lyricsPreview && lyricsPreviewWrap) {
                    lyricsPreview.textContent = singleFlacMeta.lyricsText.slice(0, 2000);
                    lyricsPreviewWrap.hidden = false;
                }
                return;
            }
            if (singleFlacMeta) {
                lyricsDetect.hidden = false;
                lyricsDetect.classList.remove("is-found");
                lyricsDetectTitle.textContent = "Tệp FLAC chưa có lời bài hát nhúng";
                lyricsDetectNote.textContent = "";
                if (lyricsPreviewWrap) lyricsPreviewWrap.hidden = true;
                return;
            }
            lyricsDetect.hidden = true;
            if (lyricsPreviewWrap) lyricsPreviewWrap.hidden = true;
        };

        async function inspectAlbumCard(card) {
            const row = card.querySelector("[data-track-detect]");
            const flacFile = card.querySelector('[data-track-field="FlacFile"]')?.files?.[0];
            const lyricsFile = card.querySelector('[data-track-field="LyricsFile"]')?.files?.[0];
            if (!row) return;
            if (!flacFile) {
                row.hidden = true;
                row.replaceChildren();
                return;
            }
            const meta = await inspectFlacFile(flacFile);
            const pills = [];
            if (lyricsFile) {
                pills.push({ ok: true, text: `✓ Dùng lời: ${lyricsFile.name}` });
            } else if (meta.hasLyrics) {
                pills.push({ ok: true, text: meta.syncedLyrics ? `✓ Có lời đồng bộ sẵn (${meta.lyricsLines} dòng)` : `✓ Có lời tĩnh sẵn (${meta.lyricsLines} dòng)` });
            } else {
                pills.push({ ok: false, text: "Chưa có lời nhúng trong FLAC" });
            }
            if (meta.hasCover) {
                pills.push({ ok: true, text: "✓ Có ảnh bìa nhúng trong FLAC" });
                if (!coverInput?.files?.[0] && !singleFlacMeta?.hasCover) {
                    singleFlacMeta = meta;
                    renderCoverDetect();
                }
            }
            row.replaceChildren(...pills.map(p => {
                const span = document.createElement("span");
                span.className = p.ok ? "detect-pill is-ok" : "detect-pill";
                span.textContent = p.text;
                return span;
            }));
            row.hidden = false;
        }

        singleFlacInput?.addEventListener("change", async () => {
            const file = singleFlacInput.files?.[0];
            singleFlacMeta = file ? await inspectFlacFile(file) : null;
            renderCoverDetect();
            await renderLyricsDetect();
        });
        coverInput?.addEventListener("change", renderCoverDetect);
        singleLyricsInput?.addEventListener("change", renderLyricsDetect);
        albumTrackList?.addEventListener("change", (event) => {
            const target = event.target;
            if (target.matches('[data-track-field="FlacFile"], [data-track-field="LyricsFile"]')) {
                const card = target.closest("[data-album-track]");
                if (card) inspectAlbumCard(card);
            }
        });

        // Các nút chọn nhanh chủ thể quyền (℗) và căn cứ quyền sử dụng.
        const holderInput = form.querySelector("[data-rights-holder-input]");
        const holderButtons = Array.from(form.querySelectorAll("[data-rights-holder-preset]"));
        const evidenceInput = form.querySelector("[data-rights-evidence-input]");
        const evidenceButtons = Array.from(form.querySelectorAll("[data-rights-evidence-preset]"));
        const currentYear = new Date().getFullYear();

        holderButtons.forEach((btn) => {
            btn.addEventListener("click", () => {
                if (!holderInput) return;
                const kind = btn.dataset.rightsHolderPreset;
                if (kind === "artist") {
                    const primaryName = form.querySelector("[data-artist-name]")?.value?.trim();
                    if (!primaryName) {
                        form.querySelector("[data-artist-name]")?.focus();
                        return;
                    }
                    holderInput.value = `℗ ${currentYear} ${primaryName}`;
                } else {
                    const distName = btn.dataset.distributorName || "";
                    holderInput.value = `℗ ${currentYear} ${distName}`.trim();
                }
                holderButtons.forEach(b => b.classList.toggle("is-active", b === btn));
                holderInput.focus();
            });
        });

        evidenceButtons.forEach((btn) => {
            btn.addEventListener("click", () => {
                if (!evidenceInput) return;
                evidenceInput.value = btn.dataset.rightsEvidencePreset || "";
                evidenceButtons.forEach(b => b.classList.toggle("is-active", b === btn));
                evidenceInput.focus();
            });
        });

        form.addEventListener("submit", async (event) => {
            event.preventDefault();
            syncArtists();
            if (current || !form.reportValidity()) return;
            clearErrors();
            // Một lượt giữ các bộ hủy và bộ hẹn giờ riêng để phản hồi cũ không làm đổi form.
            const run = { finished: false, startController: new AbortController() };
            current = run;
            submit.disabled = true;
            const currentSubmitHtml = submit.innerHTML;
            submit.textContent = isAlbumMode() ? "Đang gửi Album…" : "Đang gửi nhạc…";
            run.restoreButton = currentSubmitHtml;
            form.setAttribute("aria-busy", "true");
            cancel.hidden = false;
            showProgress("Đang chuẩn bị tải lên", "Đang mở phiên tải nhạc.");
            panel.scrollIntoView({ block: "center", behavior: "smooth" });
            run.deadlineTimer = setTimeout(() => fail(run,
                "Chưa nhận được kết quả sau 4 phút. Hãy kiểm tra kết nối và danh mục bài đã gửi trước khi thử lại."), 240000);
            try {
                const token = form.querySelector('input[name="__RequestVerificationToken"]').value;
                // Mở lượt theo dõi với token của form trước khi gửi dữ liệu multipart.
                const start = await fetch(form.dataset.progressStart, {
                    method: "POST", credentials: "same-origin", signal: run.startController.signal,
                    headers: { Accept: "application/json", "X-Requested-With": "XMLHttpRequest" },
                    body: new URLSearchParams({ __RequestVerificationToken: token }),
                });
                if (run.finished) return;
                if (!start.ok || start.redirected || !(start.headers.get("content-type") || "").includes("application/json")) {
                    throw new Error("Chưa mở được phiên tải nhạc. Hãy tải lại trang để làm mới đăng nhập rồi thử lại.");
                }
                const result = await start.json();
                if (!result.uploadId || !/^[a-f\d]{32}$/i.test(result.uploadId)) throw new Error("Chưa mở được phiên tải nhạc. Vui lòng thử lại.");
                run.uploadId = result.uploadId;
                if (run.finished) return;
                const payload = new FormData(form);
                payload.set("UploadId", run.uploadId);
                // Dùng XMLHttpRequest để nhận sự kiện đo số byte đã gửi lên.
                const xhr = run.xhr = new XMLHttpRequest();
                xhr.open("POST", form.action);
                xhr.setRequestHeader("Accept", "application/json");
                xhr.setRequestHeader("X-Requested-With", "XMLHttpRequest");
                xhr.timeout = 240000;
                xhr.upload.addEventListener("progress", (progress) => {
                    if (run.finished) return;
                    const percent = progress.lengthComputable ? progress.loaded / progress.total * 100 : null;
                    showProgress("Đang tải tệp lên", "Đang gửi tệp nhạc và thông tin lên máy chủ.", percent);
                });
                // Sự kiện này chỉ báo tệp đã gửi xong. Sau đó bắt đầu đọc tiến độ xử lý từ máy chủ.
                xhr.upload.addEventListener("load", () => {
                    if (run.finished) return;
                    showProgress("Đã tải tệp lên · 100%", "Máy chủ đang kiểm tra FLAC và tạo các bản MP3.");
                    poll(run);
                });
                // Phản hồi của toàn yêu cầu cho biết bài đã được lưu hay còn lỗi cần hiển thị.
                xhr.addEventListener("load", () => {
                    if (run.finished) return;
                    let response;
                    try { response = JSON.parse(xhr.responseText); } catch (_) { /* Session redirects and server errors can return HTML. */ }
                    if (xhr.status >= 200 && xhr.status < 300 && response && typeof response.redirectUrl === "string") {
                        // Chỉ mở đường dẫn hồ sơ cùng website sau khi máy chủ xác nhận thành công.
                        const target = new URL(response.redirectUrl, window.location.href);
                        if (target.origin !== window.location.origin) {
                            fail(run, "Không mở được hồ sơ bài hát. Hãy kiểm tra danh mục bài đã gửi.");
                            return;
                        }
                        stop(run);
                        showProgress("Đã gửi bài thành công", "Đang mở hồ sơ bài hát.", 100);
                        window.location.assign(target.href);
                        return;
                    }
                    const login = xhr.status === 401 || xhr.status === 403 || /\/Account\/Login(?:\?|$)/i.test(xhr.responseURL);
                    fail(run, login ? "Phiên đăng nhập đã hết hoặc không còn quyền gửi bài. Hãy đăng nhập lại."
                        : response && typeof response.message === "string" ? response.message
                        : "Chưa gửi được bản nhạc. Kiểm tra thông tin bên dưới hoặc thử lại.", response && response.errors);
                });
                xhr.addEventListener("error", () => fail(run, "Mất kết nối khi tải hoặc xử lý nhạc. Hãy kiểm tra mạng và danh mục bài đã gửi trước khi thử lại."));
                xhr.addEventListener("timeout", () => fail(run, "Máy chủ chưa phản hồi kịp. Hãy kiểm tra danh mục bài đã gửi trước khi thử lại."));
                xhr.addEventListener("abort", () => {
                    if (!run.finished) fail(run, "Đã dừng tải nhạc. Bạn có thể kiểm tra lại rồi gửi tiếp.");
                });
                showProgress("Đang tải tệp lên", "Đang gửi tệp nhạc và thông tin lên máy chủ.", 0);
                xhr.send(payload);
            } catch (error) {
                if (!run.finished) fail(run, error.message || "Chưa kết nối được tới máy chủ. Vui lòng thử lại.");
            }
        });
    });
})();
