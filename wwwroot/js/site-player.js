(() => {
    const player = document.querySelector("[data-site-player]");
    // Mỗi nút phát chứa thông tin bài và URL do Razor tạo. Thứ tự nút là thứ tự phát trên trang.
    const tracks = Array.from(document.querySelectorAll("[data-track-play]"));
    if (!player || !tracks.length) return;

    const control = name => player.querySelector(`[data-player-${name}]`);
    const audio = control("audio");
    const cover = control("cover");
    const title = control("title");
    const artist = control("artist");
    const toggle = control("toggle");
    const previous = control("prev");
    const next = control("next");
    const elapsed = control("elapsed");
    const duration = control("duration");
    const seek = control("seek");
    const volume = control("volume");
    const mute = control("mute");
    const download = control("download");
    const close = control("close");
    const stageToggle = control("stage-toggle");

    const stage = document.querySelector("[data-player-stage]");
    const stageClose = stage?.querySelector("[data-stage-close]");
    const stageCover = stage?.querySelector("[data-stage-cover]");
    const stageTitle = stage?.querySelector("[data-stage-title]");
    const stageArtist = stage?.querySelector("[data-stage-artist]");
    const stageStatus = stage?.querySelector("[data-stage-status]");
    const stageStatusText = stage?.querySelector("[data-stage-status-text]");
    const detailStudio = document.querySelector("[data-detail-studio]");
    const detailSongId = detailStudio?.dataset.songId ?? null;
    const visualizerPanels = Array.from(document.querySelectorAll("[data-visualizer-panel]"));
    const visualizerGlows = Array.from(document.querySelectorAll("[data-visualizer-glow]"));
    const visualizerHints = Array.from(document.querySelectorAll("[data-visualizer-hint]"));
    const waveCanvases = {
        mini: document.querySelector('[data-wave-canvas="mini"]'),
        stage: document.querySelector('[data-wave-canvas="stage"]'),
        detail: document.querySelector('[data-wave-canvas="detail"]')
    };

    const lyricsViews = ["stage", "detail"]
        .map(key => {
            const viewport = document.querySelector(`[data-lyrics-viewport="${key}"]`);
            if (!viewport) return null;
            return {
                key,
                viewport,
                badge: document.querySelector(`[data-lyrics-badge="${key}"]`),
                recenter: document.querySelector(`[data-lyrics-recenter="${key}"]`),
                lines: [],
                synced: false,
                activeIndex: -1,
                manualUntil: 0,
                songId: key === "detail" ? detailSongId : null
            };
        })
        .filter(Boolean);

    const page = document.documentElement;
    const otherAudio = document.querySelectorAll("audio:not([data-player-audio])");
    const native = document.querySelector("[data-player-native]");
    const qualityFallback = document.querySelector("[data-quality-fallback]");
    const qualityPickers = Array.from(document.querySelectorAll("[data-quality-picker]"), picker => ({
        picker,
        forDetail: picker.dataset.qualityPicker === "detail",
        summary: picker.querySelector("summary"),
        label: picker.querySelector("[data-quality-label]"),
        mp3: picker.querySelector('[data-quality-option="mp3"]'),
        mp3Label: picker.querySelector("[data-quality-mp3-label]"),
        flac: picker.querySelector('[data-quality-option="flac"]'),
        vip: picker.querySelector("[data-quality-vip]"),
        unavailable: picker.querySelector("[data-quality-unavailable]")
    }));
    // Chỉ đưa FLAC vào lựa chọn khi trình duyệt hỗ trợ và máy chủ đã cấp URL cho bài.
    const supportsFlac = Boolean(audio.canPlayType("audio/flac"));
    const preferredQualities = new Map();
    const tracksById = new Map(tracks.map(track => [track.dataset.trackId, track]));
    const lyricsCache = new Map();
    const favoriteControls = Array.from(document.querySelectorAll("[data-favorite-form]"), form => ({
        form,
        id: form.elements.namedItem("id"),
        isFavorite: form.elements.namedItem("isFavorite"),
        button: form.querySelector("[data-favorite-button]")
    }));
    const playerFavorite = favoriteControls.find(({ form }) => form.closest("[data-player-favorite]"));
    const favoriteStatus = document.querySelector("[data-favorite-status]");
    const favoriteCount = document.querySelector("[data-favorite-count]");
    const favoriteEmpty = document.querySelector("[data-favorite-empty]");
    // Ghi nhận ID đang gửi để tránh thao tác trùng từ nút trên thẻ bài và trên thanh phát.
    const pendingFavorites = new Set();

    let current = -1;
    let flac = false;
    let qualityStatus = "";
    let wantsPlayback = false;
    let sourceVersion = 0;
    let resumeAt = 0;
    let favoriteStatusTimeout;
    let stageOpen = false;
    let lyricsRequestVersion = 0;

    // Trạng thái Web Audio API cho cột sóng đa sắc mượt theo delta-time (60Hz / 120Hz / 144Hz / 240Hz).
    const FULL_BARS = 60;
    const MINI_BARS = 18;
    const prefersReducedMotion = window.matchMedia?.("(prefers-reduced-motion: reduce)")?.matches ?? false;
    let audioCtx = null;
    let analyser = null;
    let freqData = null;
    let audioGraphFailed = false;
    let rafId = 0;
    let lastFrameTs = 0;
    const fullRaw = new Float32Array(FULL_BARS);
    const fullLevels = new Float32Array(FULL_BARS);
    const fullPeaks = new Float32Array(FULL_BARS);
    const fullPeakHold = new Float32Array(FULL_BARS);
    const fullPeakVel = new Float32Array(FULL_BARS);
    const miniRaw = new Float32Array(MINI_BARS);
    const miniLevels = new Float32Array(MINI_BARS);
    const idleFullLevels = new Float32Array(FULL_BARS);
    const idleFullPeaks = new Float32Array(FULL_BARS);

    // Dải màu đa sắc mượt theo tần số: ngọc lam -> xanh chanh -> vàng hổ phách -> san hô hồng.
    const SPECTRUM_STOPS = [
        [45, 232, 200],
        [152, 242, 122],
        [218, 247, 130],
        [255, 205, 96],
        [255, 118, 138]
    ];

    function spectrumColorAt(t) {
        const clamped = Math.max(0, Math.min(1, t));
        const scaled = clamped * (SPECTRUM_STOPS.length - 1);
        const idx = Math.min(SPECTRUM_STOPS.length - 2, Math.floor(scaled));
        const frac = scaled - idx;
        const a = SPECTRUM_STOPS[idx];
        const b = SPECTRUM_STOPS[idx + 1];
        return [
            Math.round(a[0] + (b[0] - a[0]) * frac),
            Math.round(a[1] + (b[1] - a[1]) * frac),
            Math.round(a[2] + (b[2] - a[2]) * frac)
        ];
    }

    const fullBarPalette = Array.from({ length: FULL_BARS }, (_, i) => spectrumColorAt(i / (FULL_BARS - 1)));
    const miniBarPalette = Array.from({ length: MINI_BARS }, (_, i) => spectrumColorAt(i / (MINI_BARS - 1)));

    const formatTime = seconds => {
        const total = Math.max(0, Math.floor(Number.isFinite(seconds) ? seconds : 0));
        return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, "0")}`;
    };

    const formatTimestamp = seconds => {
        const total = Math.max(0, Math.floor(Number.isFinite(seconds) ? seconds : 0));
        return `${String(Math.floor(total / 60)).padStart(2, "0")}:${String(total % 60).padStart(2, "0")}`;
    };

    function renderIcon(button, icon) {
        button.querySelector("use").setAttribute("href", `#i-player-${icon}`);
    }

    function isPlayingNow() {
        return current >= 0 && !audio.paused && !audio.ended;
    }

    // --- WEB AUDIO VISUALIZER ---

    function ensureAudioGraph() {
        if (analyser || audioGraphFailed) {
            if (audioCtx && audioCtx.state === "suspended") {
                audioCtx.resume().catch(() => {});
            }
            return Boolean(analyser);
        }
        const AudioCtx = window.AudioContext || window.webkitAudioContext;
        if (!AudioCtx) {
            audioGraphFailed = true;
            return false;
        }
        try {
            audioCtx = new AudioCtx();
            analyser = audioCtx.createAnalyser();
            analyser.fftSize = 512;
            analyser.smoothingTimeConstant = prefersReducedMotion ? 0.85 : 0.62;
            const source = audioCtx.createMediaElementSource(audio);
            source.connect(analyser);
            analyser.connect(audioCtx.destination);
            freqData = new Uint8Array(analyser.frequencyBinCount);
            if (audioCtx.state === "suspended") {
                audioCtx.resume().catch(() => {});
            }
            return true;
        } catch {
            audioGraphFailed = true;
            return false;
        }
    }

    function fitCanvas(canvas) {
        if (!canvas || canvas.offsetParent === null) return null;
        const rect = canvas.getBoundingClientRect();
        if (rect.width < 4 || rect.height < 4) return null;
        const dpr = Math.min(window.devicePixelRatio || 1, 2);
        const targetW = Math.round(rect.width * dpr);
        const targetH = Math.round(rect.height * dpr);
        if (canvas.width !== targetW || canvas.height !== targetH) {
            canvas.width = targetW;
            canvas.height = targetH;
        }
        const ctx = canvas.getContext("2d");
        if (!ctx) return null;
        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
        return { ctx, width: rect.width, height: rect.height };
    }

    function roundedBar(ctx, x, y, w, h, radius) {
        const r = Math.min(radius, w / 2, h / 2);
        ctx.beginPath();
        ctx.moveTo(x + r, y);
        ctx.lineTo(x + w - r, y);
        ctx.quadraticCurveTo(x + w, y, x + w, y + r);
        ctx.lineTo(x + w, y + h - r);
        ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
        ctx.lineTo(x + r, y + h);
        ctx.quadraticCurveTo(x, y + h, x, y + h - r);
        ctx.lineTo(x, y + r);
        ctx.quadraticCurveTo(x, y, x + r, y);
        ctx.closePath();
        ctx.fill();
    }

    function sampleSpectrum(rawBuf, targetLevels, peakArray, holdArray, velArray, active, dt) {
        const count = targetLevels.length;
        let maxLevel = 0;
        let bassSum = 0;
        const maxBin = freqData ? Math.floor(freqData.length * 0.68) : 0;

        for (let i = 0; i < count; i++) {
            let target = 0;
            if (active && freqData && maxBin > 0) {
                // Ánh xạ bán logarit giúp cả dải bass, mid và treble đều nhảy sống động, không bị lệch trái.
                const ratioStart = Math.pow(i / count, 1.42);
                const ratioEnd = Math.pow((i + 1) / count, 1.42);
                const startBin = Math.min(maxBin - 1, Math.floor(ratioStart * maxBin));
                const endBin = Math.max(startBin + 1, Math.min(maxBin, Math.ceil(ratioEnd * maxBin)));
                let peakBin = 0;
                let sum = 0;
                for (let b = startBin; b < endBin; b++) {
                    const v = freqData[b];
                    sum += v;
                    if (v > peakBin) peakBin = v;
                }
                const avg = sum / ((endBin - startBin) * 255);
                target = avg * 0.65 + (peakBin / 255) * 0.35;
                target = Math.min(1, Math.pow(target, 1.08) * (0.94 + (i / count) * 0.45));
            }
            rawBuf[i] = target;
        }

        // Làm mượt theo delta-time để tốc độ phản hồi đồng nhất hoàn toàn giữa 60Hz, 120Hz, 144Hz và 240Hz.
        const attackRate = prefersReducedMotion ? 10 : 28;
        const releaseRate = active ? (prefersReducedMotion ? 5 : 9.5) : 7.5;
        const attackAlpha = 1 - Math.exp(-attackRate * dt);
        const releaseAlpha = 1 - Math.exp(-releaseRate * dt);

        for (let i = 0; i < count; i++) {
            // Trộn nhẹ với 2 cột liền kề tạo chuyển động sóng mượt như dải lụa.
            const left = rawBuf[Math.max(0, i - 1)];
            const right = rawBuf[Math.min(count - 1, i + 1)];
            const blended = rawBuf[i] * 0.74 + (left + right) * 0.13;

            const prev = targetLevels[i];
            const alpha = blended > prev ? attackAlpha : releaseAlpha;
            const nextVal = prev + (blended - prev) * alpha;
            targetLevels[i] = nextVal < 0.002 ? 0 : nextVal;
            if (targetLevels[i] > maxLevel) maxLevel = targetLevels[i];
            if (i < Math.max(4, Math.floor(count * 0.22))) bassSum += targetLevels[i];

            if (peakArray && holdArray && velArray) {
                if (targetLevels[i] >= peakArray[i]) {
                    peakArray[i] = targetLevels[i];
                    holdArray[i] = 0.14;
                    velArray[i] = 0;
                } else if (holdArray[i] > 0) {
                    holdArray[i] = Math.max(0, holdArray[i] - dt);
                } else {
                    velArray[i] += (active ? 1.55 : 2.2) * dt;
                    peakArray[i] = Math.max(targetLevels[i], peakArray[i] - velArray[i] * dt);
                    if (peakArray[i] < 0.003) peakArray[i] = 0;
                }
                if (peakArray[i] > maxLevel) maxLevel = peakArray[i];
            }
        }
        return { maxLevel, bass: bassSum / Math.max(4, Math.floor(count * 0.22)) };
    }

    function drawFullBars(canvas, levels, peaks) {
        const surface = fitCanvas(canvas);
        if (!surface) return;
        const { ctx, width, height } = surface;
        ctx.clearRect(0, 0, width, height);

        const padX = Math.max(14, width * 0.038);
        const baselineY = height * 0.74;
        const maxBarH = height * 0.60;
        const usableW = width - padX * 2;
        const step = usableW / levels.length;
        const barW = Math.max(2.5, step * 0.64);

        // Đường chân sóng ánh nhẹ nhiều sắc độ.
        const baseGrad = ctx.createLinearGradient(padX, 0, width - padX, 0);
        baseGrad.addColorStop(0, "rgba(45, 232, 200, 0.22)");
        baseGrad.addColorStop(0.45, "rgba(211, 245, 154, 0.24)");
        baseGrad.addColorStop(0.75, "rgba(255, 205, 96, 0.22)");
        baseGrad.addColorStop(1, "rgba(255, 118, 138, 0.22)");
        ctx.strokeStyle = baseGrad;
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.moveTo(padX, baselineY + 1.5);
        ctx.lineTo(width - padX, baselineY + 1.5);
        ctx.stroke();

        for (let i = 0; i < levels.length; i++) {
            const val = levels[i];
            const barH = Math.max(4, val * maxBarH);
            const x = padX + i * step + (step - barW) / 2;
            const y = baselineY - barH;
            const [r, g, b] = fullBarPalette[i];

            // Gradient đứng cho từng cột: chân sâu đậm -> thân rực rỡ -> đỉnh sáng mịn.
            const barGrad = ctx.createLinearGradient(0, y, 0, baselineY);
            const tipR = Math.min(255, r + 55);
            const tipG = Math.min(255, g + 55);
            const tipB = Math.min(255, b + 55);
            barGrad.addColorStop(0, `rgb(${tipR}, ${tipG}, ${tipB})`);
            barGrad.addColorStop(0.42, `rgb(${r}, ${g}, ${b})`);
            barGrad.addColorStop(1, `rgba(${Math.round(r * 0.42)}, ${Math.round(g * 0.45)}, ${Math.round(b * 0.48)}, 0.92)`);

            ctx.fillStyle = barGrad;
            roundedBar(ctx, x, y, barW, barH, barW / 2);

            // Phản chiếu gương mềm theo đúng màu cột phía trên.
            const refH = Math.max(2, barH * 0.30);
            const refGrad = ctx.createLinearGradient(0, baselineY + 3, 0, baselineY + 3 + refH);
            refGrad.addColorStop(0, `rgba(${r}, ${g}, ${b}, ${0.14 + val * 0.22})`);
            refGrad.addColorStop(1, `rgba(${r}, ${g}, ${b}, 0)`);
            ctx.fillStyle = refGrad;
            roundedBar(ctx, x, baselineY + 3.5, barW, refH, barW / 2);

            // Đỉnh peak nổi rơi mượt theo trọng lực.
            const peak = peaks[i];
            if (peak > 0.03) {
                const peakY = baselineY - Math.max(6, peak * maxBarH) - 5.5;
                ctx.fillStyle = `rgba(${tipR}, ${tipG}, ${tipB}, 0.94)`;
                roundedBar(ctx, x, peakY, barW, 2.8, 1.4);
            }
        }
    }

    function drawMiniWave(canvas, levels) {
        const surface = fitCanvas(canvas);
        if (!surface) return;
        const { ctx, width, height } = surface;
        ctx.clearRect(0, 0, width, height);

        const step = width / levels.length;
        const barW = Math.max(2, step * 0.60);

        for (let i = 0; i < levels.length; i++) {
            const h = Math.max(3, levels[i] * (height - 2));
            const x = i * step + (step - barW) / 2;
            const y = (height - h) / 2;
            const [r, g, b] = miniBarPalette[i];
            ctx.fillStyle = `rgb(${r}, ${g}, ${b})`;
            roundedBar(ctx, x, y, barW, h, barW / 2);
        }
    }

    function updateVisualizerChrome(playing, bass) {
        for (const panel of visualizerPanels) {
            const isDetail = panel.dataset.visualizerPanel === "detail";
            const active = playing && (!isDetail || tracks[current]?.dataset.trackId === detailSongId);
            panel.classList.toggle("is-playing", active);
        }
        for (const glow of visualizerGlows) {
            const isDetail = glow.dataset.visualizerGlow === "detail";
            const active = playing && (!isDetail || tracks[current]?.dataset.trackId === detailSongId);
            const intensity = active ? Math.min(1, bass * 1.45) : 0;
            glow.style.opacity = String((0.16 + intensity * 0.56).toFixed(3));
            glow.style.transform = `scale(${(0.92 + intensity * 0.24).toFixed(3)})`;
        }
        for (const hint of visualizerHints) {
            const isDetail = hint.dataset.visualizerHint === "detail";
            if (isDetail && current >= 0 && tracks[current]?.dataset.trackId !== detailSongId) {
                hint.textContent = "Đang phát bài khác — bấm Phát phía trên để xem sóng bài này";
            } else {
                hint.textContent = playing ? "" : "Bấm Phát để xem sóng âm thời gian thực";
            }
        }
        if (stageStatus) stageStatus.classList.toggle("is-playing", playing);
        if (stageStatusText) stageStatusText.textContent = playing ? "Đang phát · Phổ âm thanh trực tiếp" : "Đã tạm dừng";
    }

    function renderVisualizerFrame(timestamp) {
        rafId = 0;
        const now = typeof timestamp === "number" ? timestamp : performance.now();
        const dt = lastFrameTs > 0 ? Math.min(0.05, Math.max(0.001, (now - lastFrameTs) / 1000)) : 1 / 60;
        lastFrameTs = now;

        const playing = isPlayingNow();
        if (playing && analyser && freqData) {
            analyser.getByteFrequencyData(freqData);
        }

        const fullStats = sampleSpectrum(fullRaw, fullLevels, fullPeaks, fullPeakHold, fullPeakVel, playing, dt);
        const miniStats = sampleSpectrum(miniRaw, miniLevels, null, null, null, playing, dt);

        if (waveCanvases.mini) drawMiniWave(waveCanvases.mini, miniLevels);
        if (waveCanvases.stage && stageOpen) {
            drawFullBars(waveCanvases.stage, fullLevels, fullPeaks);
        }
        if (waveCanvases.detail) {
            const detailActive = playing && tracks[current]?.dataset.trackId === detailSongId;
            drawFullBars(
                waveCanvases.detail,
                detailActive ? fullLevels : idleFullLevels,
                detailActive ? fullPeaks : idleFullPeaks
            );
        }

        updateVisualizerChrome(playing, fullStats.bass);
        if (playing) syncLyricsToTime(audio.currentTime);

        // Tiếp tục chạy ở tần số quét thật của màn hình khi đang phát hoặc khi cột sóng đang hạ mượt về 0.
        if (playing || fullStats.maxLevel > 0.003 || miniStats.maxLevel > 0.003) {
            rafId = window.requestAnimationFrame(renderVisualizerFrame);
        } else {
            lastFrameTs = 0;
        }
    }

    function kickVisualizer() {
        if (!rafId) {
            lastFrameTs = 0;
            rafId = window.requestAnimationFrame(renderVisualizerFrame);
        }
    }

    // --- SYNCHRONIZED LYRICS (LRC) ---

    function hydrateDetailLyricsFromDom() {
        const detailView = lyricsViews.find(v => v.key === "detail");
        if (!detailView) return;
        const nodes = Array.from(detailView.viewport.querySelectorAll("[data-lyric-index]"));
        if (!nodes.length) return;
        let hasTimed = false;
        detailView.lines = nodes.map(node => {
            const rawTime = node.dataset.lyricTime;
            const time = rawTime !== undefined && rawTime !== "" ? Number(rawTime) : null;
            if (Number.isFinite(time)) hasTimed = true;
            return {
                time: Number.isFinite(time) ? time : null,
                text: node.querySelector(".lyrics-text")?.textContent ?? "",
                element: node
            };
        });
        detailView.synced = hasTimed;
    }

    function renderLyricsView(view, payload, songId) {
        view.songId = songId;
        view.activeIndex = -1;
        view.manualUntil = 0;
        if (view.recenter) view.recenter.hidden = true;

        if (!payload || !payload.hasLyrics || !payload.lines?.length) {
            view.lines = [];
            view.synced = false;
            if (view.badge) view.badge.textContent = "Chưa có lời";
            view.viewport.innerHTML = '<p class="lyrics-empty">Bài hát này chưa có lời đồng bộ (.lrc).</p>';
            return;
        }

        view.synced = Boolean(payload.synced);
        if (view.badge) view.badge.textContent = view.synced ? "Đồng bộ · LRC" : "Lời tĩnh";

        const list = document.createElement("ol");
        list.className = "lyrics-list";
        const renderedLines = [];

        payload.lines.forEach((line, index) => {
            const li = document.createElement("li");
            li.className = "lyrics-line";
            li.dataset.lyricIndex = String(index);

            const hasTime = typeof line.time === "number" && Number.isFinite(line.time);
            if (hasTime) {
                li.dataset.lyricTime = String(line.time);
                const btn = document.createElement("button");
                btn.type = "button";
                btn.className = "lyrics-line-btn";
                btn.dataset.lyricSeek = String(line.time);

                const stamp = document.createElement("span");
                stamp.className = "lyrics-timestamp";
                stamp.textContent = formatTimestamp(line.time);

                const text = document.createElement("span");
                text.className = "lyrics-text";
                text.textContent = line.text;

                btn.append(stamp, text);
                li.append(btn);
            } else {
                const text = document.createElement("span");
                text.className = "lyrics-text";
                text.textContent = line.text;
                li.append(text);
            }

            list.append(li);
            renderedLines.push({ time: hasTime ? line.time : null, text: line.text, element: li });
        });

        view.lines = renderedLines;
        view.viewport.replaceChildren(list);
        view.viewport.scrollTop = 0;
    }

    function scrollLyricIntoCenter(view, lineEl, force = false) {
        if (!lineEl || view.viewport.offsetParent === null) return;
        const now = performance.now();
        if (!force && now < view.manualUntil) {
            if (view.recenter) view.recenter.hidden = false;
            return;
        }
        if (view.recenter) view.recenter.hidden = true;
        const targetTop = lineEl.offsetTop - view.viewport.clientHeight / 2 + lineEl.offsetHeight / 2;
        view.viewport.scrollTo({
            top: Math.max(0, targetTop),
            behavior: prefersReducedMotion ? "auto" : "smooth"
        });
    }

    function syncLyricsToTime(currentTime, forceScroll = false) {
        if (current < 0) return;
        const playingSongId = tracks[current]?.dataset.trackId;
        const lookaheadTime = (Number.isFinite(currentTime) ? currentTime : 0) + 0.12;

        for (const view of lyricsViews) {
            if (!view.synced || !view.lines.length || view.songId !== playingSongId) continue;

            let nextIndex = -1;
            for (let i = 0; i < view.lines.length; i++) {
                const t = view.lines[i].time;
                if (t !== null && t <= lookaheadTime) nextIndex = i;
                else if (t !== null && t > lookaheadTime) break;
            }

            if (nextIndex === view.activeIndex && !forceScroll) continue;
            view.activeIndex = nextIndex;

            for (let i = 0; i < view.lines.length; i++) {
                const el = view.lines[i].element;
                if (!el) continue;
                el.classList.toggle("is-active", i === nextIndex);
                el.classList.toggle("is-past", nextIndex >= 0 && i < nextIndex);
            }

            if (nextIndex >= 0) {
                scrollLyricIntoCenter(view, view.lines[nextIndex].element, forceScroll);
            }
        }
    }

    async function loadLyricsForCurrent() {
        if (current < 0) return;
        const track = tracks[current].dataset;
        const songId = track.trackId;
        const lyricsUrl = track.trackLyrics;
        const stageView = lyricsViews.find(v => v.key === "stage");
        if (!stageView || !lyricsUrl) return;

        if (lyricsCache.has(songId)) {
            renderLyricsView(stageView, lyricsCache.get(songId), songId);
            syncLyricsToTime(audio.currentTime, true);
            return;
        }

        const version = ++lyricsRequestVersion;
        if (stageView.badge) stageView.badge.textContent = "Đang tải…";
        stageView.viewport.innerHTML = '<p class="lyrics-empty">Đang tải lời bài hát…</p>';

        try {
            const response = await fetch(lyricsUrl, { headers: { Accept: "application/json" } });
            if (!response.ok) throw new Error("Lyrics request failed.");
            const payload = await response.json();
            lyricsCache.set(songId, payload);
            if (version !== lyricsRequestVersion || tracks[current]?.dataset.trackId !== songId) return;
            renderLyricsView(stageView, payload, songId);
            syncLyricsToTime(audio.currentTime, true);
        } catch {
            if (version !== lyricsRequestVersion) return;
            renderLyricsView(stageView, null, songId);
        }
    }

    function setStageOpen(open) {
        if (!stage || !stageToggle) return;
        stageOpen = Boolean(open) && current >= 0;
        stage.hidden = !stageOpen;
        stageToggle.setAttribute("aria-expanded", String(stageOpen));
        stageToggle.setAttribute("aria-label", stageOpen ? "Thu gọn sóng nhạc và lời đồng bộ" : "Mở sóng nhạc và lời đồng bộ");
        if (stageOpen) {
            syncLyricsToTime(audio.currentTime, true);
            kickVisualizer();
        }
    }

    function syncStageMeta() {
        if (current < 0) return;
        const track = tracks[current].dataset;
        if (stageCover) stageCover.src = track.trackCover;
        if (stageTitle) stageTitle.textContent = track.trackTitle;
        if (stageArtist) stageArtist.textContent = track.trackArtist;
    }

    // --- PLAYER CONTROLS ---

    // Đồng bộ nút trên thanh phát và trong danh sách theo trạng thái thật của thẻ audio.
    function renderPlayback() {
        const playing = isPlayingNow();
        const label = playing ? "Tạm dừng" : "Phát";
        toggle.setAttribute("aria-label", label);
        toggle.title = label;
        renderIcon(toggle, playing ? "pause" : "play");
        tracks.forEach((track, index) => {
            const active = index === current;
            const action = active ? label : "Phát";
            track.classList.toggle("is-current", active);
            track.setAttribute("aria-label", `${action} ${track.dataset.trackTitle}`);
            track.querySelector("[data-play-label]").textContent = action;
            renderIcon(track, active && playing ? "pause" : "play");
        });
        kickVisualizer();
    }

    // Dùng thời lượng từ tệp khi có. Trước đó hiển thị thời lượng bài do máy chủ cung cấp.
    function renderTimeline() {
        const total = Number.isFinite(audio.duration) && audio.duration > 0 ? audio.duration : 0;
        const position = total ? Math.min(audio.currentTime, total) : 0;
        elapsed.textContent = formatTime(position);
        duration.textContent = formatTime(total || Number(tracks[current]?.dataset.trackDuration));
        seek.disabled = !total;
        seek.max = total;
        seek.value = position;
        seek.style.setProperty("--range-fill", `${total ? position / total * 100 : 0}%`);
        seek.setAttribute("aria-valuetext", `${formatTime(position)} trên ${duration.textContent}`);
        syncLyricsToTime(position);
    }

    function renderVolume() {
        const silent = audio.muted || audio.volume === 0;
        const label = silent ? "Bật tiếng" : "Tắt tiếng";
        mute.setAttribute("aria-label", label);
        mute.title = label;
        renderIcon(mute, silent ? "muted" : "volume");
        volume.value = audio.muted ? 0 : audio.volume;
        volume.style.setProperty("--range-fill", `${Number(volume.value) * 100}%`);
        volume.setAttribute("aria-valuetext", `${Math.round(Number(volume.value) * 100)}%`);
    }

    function preferredFlac(index) {
        return preferredQualities.get(index) ?? (supportsFlac && Boolean(tracks[index].dataset.trackFlac));
    }

    // Hiển thị lựa chọn FLAC, lời mời xem VIP hoặc trạng thái không khả dụng theo dữ liệu của bài.
    function renderQuality() {
        for (const menu of qualityPickers) {
            const index = menu.forDetail ? 0 : current;
            menu.picker.hidden = index < 0;
            if (index < 0) {
                menu.picker.open = false;
                continue;
            }

            const track = tracks[index].dataset;
            const flacAvailable = supportsFlac && Boolean(track.trackFlac);
            const flacLocked = track.trackHasFlac === "true" && !track.trackFlac;
            const selectedFlac = index === current ? flac : preferredFlac(index);
            const format = selectedFlac ? "FLAC" : track.trackMp3Label;
            const label = (index === current && qualityStatus) || format;
            if (menu.label.textContent !== label) menu.label.textContent = label;
            menu.mp3Label.textContent = track.trackMp3Label;
            menu.mp3.setAttribute("aria-pressed", String(!selectedFlac));
            menu.flac.setAttribute("aria-pressed", String(selectedFlac));
            menu.flac.hidden = !flacAvailable;
            menu.vip.hidden = !flacLocked;
            menu.unavailable.hidden = flacAvailable || flacLocked;
        }
    }

    function chooseQuality(menu, useFlac) {
        const index = menu.forDetail ? 0 : current;
        if (index < 0 || (useFlac && (!supportsFlac || !tracks[index].dataset.trackFlac))) return;

        menu.picker.open = false;
        menu.summary.focus();
        preferredQualities.set(index, useFlac);
        if (index === current && (flac !== useFlac || audio.error)) {
            // Giữ vị trí đang nghe để phát tiếp từ đó sau khi đổi nguồn MP3 hoặc FLAC.
            loadSource(useFlac, audio.currentTime || resumeAt, wantsPlayback);
        } else {
            renderQuality();
        }
    }

    // Chừa đúng chiều cao của thanh phát cố định để thanh không che nội dung cuối trang.
    function reserveSpace() {
        page.style.setProperty("--player-space", `${player.offsetHeight}px`);
    }

    // Bỏ qua bài đã bị ẩn khỏi danh sách yêu thích khi tìm bài trước hoặc sau.
    function adjacentTrack(direction) {
        for (let index = current + direction; tracks[index]; index += direction) {
            if (!tracks[index].closest("[data-favorite-row][hidden]")) return index;
        }
        return -1;
    }

    function renderQueue() {
        previous.disabled = adjacentTrack(-1) < 0;
        next.disabled = adjacentTrack(1) < 0;
    }

    // Đồng bộ nút yêu thích của bài đang phát với các nút khác dùng cùng ID bài hát.
    function renderFavorites() {
        if (playerFavorite && current >= 0) playerFavorite.id.value = tracks[current].dataset.trackId;
        for (const control of favoriteControls) {
            const track = tracksById.get(control.id.value);
            if (!track) continue;
            const saved = track.dataset.trackFavorite === "true";
            control.isFavorite.value = String(!saved);
            control.button.setAttribute("aria-pressed", String(saved));
            control.button.setAttribute("aria-disabled", String(pendingFavorites.has(control.id.value)));
            control.button.setAttribute("aria-label", `Yêu thích ${track.dataset.trackTitle}`);
            control.button.title = saved ? "Bỏ yêu thích" : "Thêm vào Yêu thích";
        }
    }

    function updateFavoritesList(track, isFavorite) {
        const row = track.closest("[data-favorite-row]");
        if (!row) return;
        if (!isFavorite && row.contains(document.activeElement)) {
            document.querySelector("#favorites-title").focus();
        }
        row.hidden = !isFavorite;
        const count = document.querySelectorAll("[data-favorite-row]:not([hidden])").length;
        favoriteCount.textContent = `${count} bài hát`;
        favoriteEmpty.hidden = count > 0;
        if (current >= 0) renderQueue();
    }

    function announceFavorite(message) {
        window.clearTimeout(favoriteStatusTimeout);
        favoriteStatus.textContent = message;
        favoriteStatusTimeout = window.setTimeout(() => {
            favoriteStatus.textContent = "";
        }, 3500);
    }

    // Gửi form bằng fetch và cập nhật từ phản hồi máy chủ để bài đang phát tiếp tục nghe.
    async function saveFavorite(event, control) {
        event.preventDefault();
        const id = control.id.value;
        const track = tracksById.get(id);
        if (!track || pendingFavorites.has(id)) return;

        const body = new FormData(control.form);
        pendingFavorites.add(id);
        renderFavorites();
        try {
            const response = await fetch(control.form.action, {
                method: "POST",
                headers: { Accept: "application/json" },
                body
            });
            if (!response.ok || response.redirected) throw new Error("Favorite request failed.");
            const { isFavorite } = await response.json();
            if (typeof isFavorite !== "boolean") throw new Error("Invalid favorite response.");
            track.dataset.trackFavorite = String(isFavorite);
            updateFavoritesList(track, isFavorite);
            announceFavorite(isFavorite ? "Đã lưu vào Bài hát yêu thích." : "Đã bỏ khỏi Bài hát yêu thích.");
        } catch {
            announceFavorite("Chưa cập nhật được bài hát yêu thích. Vui lòng thử lại.");
        } finally {
            pendingFavorites.delete(id);
            renderFavorites();
        }
    }

    function play() {
        wantsPlayback = true;
        ensureAudioGraph();
        // Bỏ qua lỗi từ lệnh phát nguồn cũ khi người dùng vừa đổi bài hoặc đổi chất lượng.
        const version = sourceVersion;
        audio.play().catch(error => {
            if (version !== sourceVersion || error.name === "AbortError" || audio.error) return;
            wantsPlayback = false;
            qualityStatus = "Nhấn Phát để thử lại";
            renderQuality();
            renderPlayback();
        });
        renderPlayback();
    }

    function loadSource(useFlac, position, shouldPlay) {
        const track = tracks[current].dataset;
        sourceVersion++;
        flac = useFlac;
        resumeAt = position;
        qualityStatus = "Đang tải";
        audio.preload = shouldPlay ? "none" : "metadata";
        audio.src = useFlac ? track.trackFlac : track.trackMp3;
        renderQuality();
        renderTimeline();
        if (shouldPlay) play();
        else renderPlayback();
    }

    // Chọn bài, cập nhật bìa, nạp lời đồng bộ rồi phát từ vị trí chỉ định.
    function select(index, startAt = 0) {
        if (!tracks[index]) return;
        current = index;
        const track = tracks[current].dataset;
        cover.src = track.trackCover;
        title.href = track.trackDetail;
        title.textContent = track.trackTitle;
        artist.textContent = track.trackArtist;
        syncStageMeta();
        renderQueue();
        renderFavorites();
        download.hidden = !track.trackDownload;
        if (track.trackDownload) download.href = track.trackDownload;
        else download.removeAttribute("href");
        player.hidden = false;
        reserveSpace();
        loadSource(preferredFlac(index), startAt, true);
        loadLyricsForCurrent();
    }

    function togglePlayback() {
        if (current < 0) return;
        if (!audio.paused) {
            wantsPlayback = false;
            audio.pause();
        } else if (audio.error) {
            select(current);
        } else {
            play();
        }
    }

    // Khi đóng thanh phát, giải phóng nguồn audio và đưa bàn phím về nút đã mở thanh.
    function dismiss(restoreFocus) {
        if (current < 0) return;
        const trigger = tracks[current];
        setStageOpen(false);
        current = -1;
        qualityStatus = "";
        wantsPlayback = false;
        sourceVersion++;
        audio.pause();
        audio.removeAttribute("src");
        audio.load();
        player.hidden = true;
        page.style.removeProperty("--player-space");
        renderPlayback();
        renderQuality();
        if (restoreFocus) {
            const target = trigger.closest("[data-favorite-row][hidden]")
                ? document.querySelector("#favorites-title") : trigger;
            target.focus({ preventScroll: true });
        }
    }

    // Giữ liên kết mặc định cho thao tác mở tab mới. Nhấp thường điều khiển thanh phát ngay trên trang.
    tracks.forEach((track, index) => {
        track.hidden = false;
        track.addEventListener("click", event => {
            if (event.button !== 0 || event.metaKey || event.ctrlKey || event.altKey || event.shiftKey) return;
            event.preventDefault();
            if (index === current) togglePlayback();
            else select(index);
        });
    });
    if (native) native.hidden = true;
    if (qualityFallback) qualityFallback.hidden = true;
    for (const favorite of favoriteControls) {
        favorite.form.addEventListener("submit", event => saveFavorite(event, favorite));
    }
    for (const menu of qualityPickers) {
        menu.mp3.addEventListener("click", () => chooseQuality(menu, false));
        menu.flac.addEventListener("click", () => chooseQuality(menu, true));
        menu.picker.addEventListener("keydown", event => {
            if (event.key !== "Escape" || !menu.picker.open) return;
            event.preventDefault();
            menu.picker.open = false;
            menu.summary.focus();
        });
    }
    if (stageToggle) {
        stageToggle.addEventListener("click", () => setStageOpen(!stageOpen));
    }
    if (stageClose) {
        stageClose.addEventListener("click", () => {
            setStageOpen(false);
            stageToggle?.focus();
        });
    }
    for (const view of lyricsViews) {
        const markManualScroll = () => {
            if (isPlayingNow() && view.synced) {
                view.manualUntil = performance.now() + 4000;
            }
        };
        view.viewport.addEventListener("wheel", markManualScroll, { passive: true });
        view.viewport.addEventListener("touchstart", markManualScroll, { passive: true });
        view.viewport.addEventListener("pointerdown", markManualScroll, { passive: true });
        view.recenter?.addEventListener("click", () => {
            view.manualUntil = 0;
            view.recenter.hidden = true;
            if (view.activeIndex >= 0 && view.lines[view.activeIndex]?.element) {
                scrollLyricIntoCenter(view, view.lines[view.activeIndex].element, true);
            }
        });
        // Bấm vào câu lời để tua thẳng đến mốc giây tương ứng (hoặc bắt đầu phát trên trang chi tiết).
        view.viewport.addEventListener("click", event => {
            const btn = event.target.closest("[data-lyric-seek]");
            if (!btn) return;
            const targetTime = Number(btn.dataset.lyricSeek);
            if (!Number.isFinite(targetTime)) return;
            view.manualUntil = 0;
            if (view.key === "detail" && (current < 0 || tracks[current]?.dataset.trackId !== detailSongId)) {
                select(0, targetTime);
                return;
            }
            if (current < 0) return;
            if (Number.isFinite(audio.duration) && audio.duration > 0) {
                audio.currentTime = Math.min(targetTime, audio.duration);
            } else {
                resumeAt = targetTime;
            }
            if (audio.paused) play();
            renderTimeline();
            syncLyricsToTime(targetTime, true);
        });
    }

    document.addEventListener("click", event => {
        for (const { picker } of qualityPickers) {
            if (picker.open && !picker.contains(event.target)) picker.open = false;
        }
    });
    document.addEventListener("keydown", event => {
        if (event.key === "Escape" && stageOpen) {
            event.preventDefault();
            setStageOpen(false);
            stageToggle?.focus();
        }
    });
    toggle.addEventListener("click", togglePlayback);
    previous.addEventListener("click", () => select(adjacentTrack(-1)));
    next.addEventListener("click", () => select(adjacentTrack(1)));
    close.addEventListener("click", () => dismiss(true));
    // Dừng phát khi rời trang MVC đang giữ phần tử audio.
    window.addEventListener("pagehide", () => dismiss(false));
    if (window.ResizeObserver) new ResizeObserver(reserveSpace).observe(player);
    else window.addEventListener("resize", reserveSpace);
    window.addEventListener("resize", kickVisualizer);

    seek.addEventListener("input", () => {
        if (seek.disabled) return;
        audio.currentTime = Number(seek.value);
        renderTimeline();
    });
    volume.addEventListener("input", () => {
        audio.volume = Number(volume.value);
        audio.muted = false;
    });
    mute.addEventListener("click", () => {
        if (audio.volume === 0) audio.volume = 1;
        else audio.muted = !audio.muted;
    });

    // Chờ nguồn mới có thời lượng rồi khôi phục vị trí nghe trong phạm vi của tệp.
    audio.addEventListener("loadedmetadata", () => {
        if (current < 0) return;
        if (resumeAt > 0 && Number.isFinite(audio.duration)) {
            audio.currentTime = Math.min(resumeAt, audio.duration);
            resumeAt = 0;
        }
        qualityStatus = "";
        renderQuality();
        renderTimeline();
        syncLyricsToTime(audio.currentTime, true);
    });
    audio.addEventListener("timeupdate", renderTimeline);
    audio.addEventListener("durationchange", renderTimeline);
    audio.addEventListener("volumechange", renderVolume);
    // Khi bắt đầu phát một nguồn, tạm dừng các phần tử audio còn lại trên trang.
    audio.addEventListener("play", () => {
        ensureAudioGraph();
        otherAudio.forEach(preview => preview.pause());
        renderPlayback();
    });
    otherAudio.forEach(preview => preview.addEventListener("play", () => {
        wantsPlayback = false;
        audio.pause();
    }));
    audio.addEventListener("pause", renderPlayback);
    // Tự phát bài tiếp theo nếu danh sách còn bài khả dụng.
    audio.addEventListener("ended", () => {
        const following = current >= 0 ? adjacentTrack(1) : -1;
        if (following >= 0) select(following);
        else {
            wantsPlayback = false;
            renderPlayback();
        }
    });
    // Nếu FLAC phát lỗi, thử lại bằng MP3 tại vị trí đã lưu. Lỗi MP3 được hiển thị trên thanh phát.
    audio.addEventListener("error", () => {
        if (current < 0 || !audio.error) return;
        if (flac) loadSource(false, audio.currentTime || resumeAt, wantsPlayback);
        else {
            wantsPlayback = false;
            qualityStatus = "Không phát được bài này";
            renderQuality();
            renderPlayback();
        }
    });

    hydrateDetailLyricsFromDom();
    renderQuality();
    renderVolume();
    kickVisualizer();
})();
