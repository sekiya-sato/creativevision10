// HHTターミナルが使うブラウザ機能。業務の判断は .NET 側で行う。

export const load = key => localStorage.getItem(key);
export const save = (key, value) => localStorage.setItem(key, value);

// ---- 同じブラウザの2つ目のタブを止める（保存データの上書き防止） ----
export function acquireLock() {
	// Web Locks は HTTPS か localhost でだけ使える
	if (!navigator.locks) return true;
	return new Promise(resolve => {
		navigator.locks.request('cvhht-terminal', { ifAvailable: true }, lock => {
			resolve(!!lock);
			return lock ? new Promise(() => { }) : undefined;
		});
	});
}

// ---- キーボード（スキャナ接続を含む） ----
const specialKeys = {
	Enter: 'Enter', Backspace: 'Back', Escape: 'Escape', ArrowUp: 'Up', ArrowDown: 'Down',
	F1: 'F1', F2: 'F2', F3: 'F3', F4: 'F4', F5: 'F5', F6: 'F6',
};

export function listenKeys(target) {
	document.addEventListener('keydown', e => {
		if (e.isComposing || e.ctrlKey || e.altKey || e.metaKey) return;
		if (e.target instanceof HTMLInputElement) return;
		const name = specialKeys[e.key] ?? (e.key.length === 1 ? 'Char' : null);
		if (!name) return;
		// ボタンにフォーカスが残っていても、Enter や空白で押し直させない
		e.preventDefault();
		target.invokeMethodAsync('OnKey', name, e.key.length === 1 ? e.key : '');
	});
}

// ---- 音と振動 ----
let audio;
document.addEventListener('click', () => {
	// 操作（クリック・タップ）を起点にしないと音を出せない
	audio ??= new (window.AudioContext ?? window.webkitAudioContext)();
	if (audio.state === 'suspended') audio.resume();
});

export function beep(ok) {
	navigator.vibrate?.(ok ? 60 : [120, 60, 120]);
	if (audio?.state !== 'running') return;
	const osc = audio.createOscillator();
	const gain = audio.createGain();
	osc.type = 'square';
	osc.frequency.value = ok ? 2000 : 300;
	gain.gain.value = 0.08;
	osc.connect(gain).connect(audio.destination);
	osc.start();
	osc.stop(audio.currentTime + (ok ? 0.08 : 0.35));
}

// ---- カメラ ----
const guideWidth = 0.86; // 読取り枠。css の .guide と合わせる
const guideHeight = 0.4;
const maxFrameWidth = 1000;
let session = 0;
let stream = null;
let cameraTarget = null;

export async function startCamera(video, target) {
	stopCamera();
	if (!navigator.mediaDevices?.getUserMedia) return 'insecure';
	const id = ++session;
	let opened;
	try {
		opened = await navigator.mediaDevices.getUserMedia({
			audio: false,
			video: { facingMode: { ideal: 'environment' }, width: { ideal: 1920 }, height: { ideal: 1080 } },
		});
	} catch (e) {
		return e.name;
	}
	if (id !== session) {
		opened.getTracks().forEach(t => t.stop());
		return 'cancelled';
	}
	stream = opened;
	cameraTarget = target;
	const track = opened.getVideoTracks()[0];
	track.addEventListener('ended', () => closeByBrowser(id));
	video.srcObject = opened;
	try {
		await video.play();
	} catch (e) {
		if (id !== session) return 'cancelled';
		stopCamera();
		return e.name;
	}
	readFrames(video, target, id);
	return track.getCapabilities?.().torch ? 'torch' : 'ok';
}

export function stopCamera() {
	session++;
	stream?.getTracks().forEach(t => t.stop());
	stream = null;
	cameraTarget = null;
}

export async function setTorch(on) {
	try {
		await stream.getVideoTracks()[0].applyConstraints({ advanced: [{ torch: on }] });
		return true;
	} catch {
		return false;
	}
}

function closeByBrowser(id) {
	if (id !== session || !cameraTarget) return;
	const target = cameraTarget;
	stopCamera();
	target.invokeMethodAsync('OnCameraClosed');
}

document.addEventListener('visibilitychange', () => {
	if (document.hidden) closeByBrowser(session);
});

async function readFrames(video, target, id) {
	const canvas = document.createElement('canvas');
	const context = canvas.getContext('2d', { willReadFrequently: true });
	while (id === session) {
		const frame = grabGuide(video, canvas, context);
		if (frame) {
			try {
				await target.invokeMethodAsync('OnFrame', frame, canvas.width, canvas.height);
			} catch (e) {
				console.error(e);
				closeByBrowser(id);
				return;
			}
		}
		await new Promise(resolve => setTimeout(resolve, 60));
	}
}

// 画面に見えている読取り枠の範囲だけを、グレースケールで切り出す
function grabGuide(video, canvas, context) {
	const vw = video.videoWidth, vh = video.videoHeight;
	if (!vw || !vh || !video.clientWidth || !video.clientHeight) return null;
	const scale = Math.max(video.clientWidth / vw, video.clientHeight / vh); // object-fit: cover
	const sw = Math.floor(video.clientWidth / scale * guideWidth);
	const sh = Math.floor(video.clientHeight / scale * guideHeight);
	const ratio = Math.min(1, maxFrameWidth / sw);
	const w = Math.floor(sw * ratio), h = Math.floor(sh * ratio);
	if (w < 1 || h < 1) return null;
	if (canvas.width !== w || canvas.height !== h) {
		canvas.width = w;
		canvas.height = h;
	}
	context.drawImage(video, (vw - sw) / 2, (vh - sh) / 2, sw, sh, 0, 0, w, h);
	const rgba = context.getImageData(0, 0, w, h).data;
	const gray = new Uint8Array(w * h);
	for (let i = 0, p = 0; i < gray.length; i++, p += 4) {
		gray[i] = (rgba[p] * 77 + rgba[p + 1] * 150 + rgba[p + 2] * 29) >> 8;
	}
	return gray;
}
