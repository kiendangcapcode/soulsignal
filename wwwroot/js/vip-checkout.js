(() => {
    "use strict";

    // Vẽ mã QR giả lập chuẩn thẩm mỹ (3 ô định vị + ô căn chỉnh + dữ liệu băm cố định theo mã đơn).
    const canvas = document.querySelector("[data-vietqr-canvas]");
    if (canvas) {
        const seedText = canvas.dataset.qrSeed || "SOULSIGNAL-VIP";
        const size = 29; // Ma trận QR Version 3 (29x29) nhìn cân đối và sắc nét.
        const grid = Array.from({ length: size }, () => new Uint8Array(size));
        const reserved = Array.from({ length: size }, () => new Uint8Array(size));

        const markFinder = (row, col) => {
            for (let r = -1; r <= 7; r++) {
                for (let c = -1; c <= 7; c++) {
                    const rr = row + r;
                    const cc = col + c;
                    if (rr < 0 || rr >= size || cc < 0 || cc >= size) continue;
                    reserved[rr][cc] = 1;
                    if (r >= 0 && r <= 6 && c >= 0 && c <= 6) {
                        const onBorder = r === 0 || r === 6 || c === 0 || c === 6;
                        const inCenter = r >= 2 && r <= 4 && c >= 2 && c <= 4;
                        grid[rr][cc] = onBorder || inCenter ? 1 : 0;
                    }
                }
            }
        };

        markFinder(0, 0);
        markFinder(0, size - 7);
        markFinder(size - 7, 0);

        // Ô căn chỉnh nhỏ (alignment pattern) ở góc dưới phải.
        const alignCenter = size - 7;
        for (let r = -2; r <= 2; r++) {
            for (let c = -2; c <= 2; c++) {
                const rr = alignCenter + r;
                const cc = alignCenter + c;
                reserved[rr][cc] = 1;
                grid[rr][cc] = Math.abs(r) === 2 || Math.abs(c) === 2 || (r === 0 && c === 0) ? 1 : 0;
            }
        }

        // Hai dải timing pattern chuẩn QR.
        for (let i = 8; i < size - 8; i++) {
            reserved[6][i] = 1;
            grid[6][i] = i % 2 === 0 ? 1 : 0;
            reserved[i][6] = 1;
            grid[i][6] = i % 2 === 0 ? 1 : 0;
        }

        // Chừa khoảng logo ở chính giữa.
        const mid = Math.floor(size / 2);
        for (let r = mid - 3; r <= mid + 3; r++) {
            for (let c = mid - 3; c <= mid + 3; c++) {
                reserved[r][c] = 1;
                grid[r][c] = 0;
            }
        }

        // Sinh bit cố định từ mã đơn + số tiền bằng PRNG xorshift32.
        let state = 2166136261 >>> 0;
        for (let i = 0; i < seedText.length; i++) {
            state ^= seedText.charCodeAt(i);
            state = Math.imul(state, 16777619) >>> 0;
        }
        const nextBit = () => {
            state ^= state << 13;
            state ^= state >>> 17;
            state ^= state << 5;
            return ((state >>> 0) % 100) < 52 ? 1 : 0;
        };

        for (let r = 0; r < size; r++) {
            for (let c = 0; c < size; c++) {
                if (!reserved[r][c]) grid[r][c] = nextBit();
            }
        }

        const px = 220;
        const dpr = Math.min(window.devicePixelRatio || 1, 2);
        canvas.width = px * dpr;
        canvas.height = px * dpr;
        const ctx = canvas.getContext("2d");
        if (ctx) {
            ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
            ctx.fillStyle = "#ffffff";
            ctx.fillRect(0, 0, px, px);

            const quiet = 10;
            const cell = (px - quiet * 2) / size;
            ctx.fillStyle = "#111912";
            for (let r = 0; r < size; r++) {
                for (let c = 0; c < size; c++) {
                    if (!grid[r][c]) continue;
                    const x = quiet + c * cell;
                    const y = quiet + r * cell;
                    ctx.fillRect(x, y, Math.ceil(cell), Math.ceil(cell));
                }
            }

            // Vẽ huy hiệu logo ss. ở chính giữa mã QR.
            const badgeSize = cell * 6.4;
            const bx = (px - badgeSize) / 2;
            const by = (px - badgeSize) / 2;
            ctx.fillStyle = "#ffffff";
            ctx.beginPath();
            ctx.roundRect(bx - 3, by - 3, badgeSize + 6, badgeSize + 6, 9);
            ctx.fill();

            ctx.fillStyle = "#182412";
            ctx.beginPath();
            ctx.roundRect(bx, by, badgeSize, badgeSize, 7);
            ctx.fill();

            ctx.fillStyle = "#d3f59a";
            ctx.font = "800 17px 'Be Vietnam Pro', 'Segoe UI', Arial, sans-serif";
            ctx.textAlign = "center";
            ctx.textBaseline = "middle";
            ctx.fillText("ss.", px / 2, px / 2 + 1);
        }
    }

    // Đồng hồ đếm ngược thời gian còn lại của mã QR thanh toán.
    const countdown = document.querySelector("[data-vip-countdown]");
    if (countdown) {
        const expiresMs = Date.parse(countdown.dataset.expiresAt || "");
        const updateTimer = () => {
            if (!Number.isFinite(expiresMs)) return;
            const remaining = Math.max(0, Math.floor((expiresMs - Date.now()) / 1000));
            const mins = String(Math.floor(remaining / 60)).padStart(2, "0");
            const secs = String(remaining % 60).padStart(2, "0");
            countdown.textContent = `${mins}:${secs}`;
            if (remaining <= 0) {
                countdown.classList.add("is-expired");
                clearInterval(timerId);
            }
        };
        updateTimer();
        const timerId = window.setInterval(updateTimer, 1000);
    }

    // Nút sao chép nhanh số tài khoản, số tiền và nội dung chuyển khoản.
    document.querySelectorAll("[data-copy-value]").forEach((btn) => {
        btn.addEventListener("click", async () => {
            const value = btn.dataset.copyValue || "";
            const original = btn.textContent;
            try {
                if (navigator.clipboard?.writeText) {
                    await navigator.clipboard.writeText(value);
                } else {
                    const tmp = document.createElement("textarea");
                    tmp.value = value;
                    tmp.style.position = "fixed";
                    tmp.style.opacity = "0";
                    document.body.appendChild(tmp);
                    tmp.select();
                    document.execCommand("copy");
                    tmp.remove();
                }
                btn.textContent = "Đã chép ✓";
                btn.classList.add("is-copied");
                window.setTimeout(() => {
                    btn.textContent = original;
                    btn.classList.remove("is-copied");
                }, 1800);
            } catch {
                btn.textContent = "Thử lại";
                window.setTimeout(() => { btn.textContent = original; }, 1500);
            }
        });
    });

    // Hiệu ứng đối soát giao dịch ngắn khi bấm "Tôi đã chuyển khoản" cho cảm giác như cổng thanh toán thật.
    const payForm = document.querySelector("[data-vip-pay-form]");
    const confirmBtn = payForm?.querySelector("[data-vip-confirm]");
    const cancelBtn = payForm?.querySelector("[data-vip-cancel]");
    const statusBox = document.querySelector("[data-vip-checking]");
    if (payForm && confirmBtn) {
        let submitting = false;
        confirmBtn.addEventListener("click", (event) => {
            if (submitting) return;
            event.preventDefault();
            submitting = true;
            confirmBtn.disabled = true;
            if (cancelBtn) cancelBtn.disabled = true;
            confirmBtn.textContent = "Đang đối soát giao dịch…";
            if (statusBox) statusBox.hidden = false;

            const hidden = document.createElement("input");
            hidden.type = "hidden";
            hidden.name = "succeeded";
            hidden.value = "true";
            payForm.appendChild(hidden);

            window.setTimeout(() => payForm.submit(), 1100);
        });
    }
})();
