import fs from 'node:fs';
import path from 'node:path';
import { performance } from 'node:perf_hooks';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const REPO_ROOT = path.resolve(__dirname, '..');
const DEV_CONFIG_PATH = path.join(REPO_ROOT, 'QuanLyThuVien', 'appsettings.Development.json');
const ARTIFACT_OUT = process.env.BENCHMARK_OUT
  || path.join(REPO_ROOT, 'tests', 'benchmark-rag-results.json');

const BASE_URL = (process.env.BASE_URL || 'http://localhost:5083').replace(/\/$/, '');
const RUN_SYNC = process.env.SKIP_SYNC !== '1';
const Q_DELAY_MS = Number(process.env.Q_DELAY_MS || 4500);

function loadCredentials() {
  if (!fs.existsSync(DEV_CONFIG_PATH)) {
    throw new Error(`Missing local dev config at ${DEV_CONFIG_PATH}`);
  }
  const cfg = JSON.parse(fs.readFileSync(DEV_CONFIG_PATH, 'utf8'));
  return {
    adminEmail: process.env.ADMIN_EMAIL || cfg?.AdminAccount?.Email,
    adminPassword: process.env.ADMIN_PASSWORD || cfg?.AdminAccount?.Password,
    demoEmail: process.env.DEMO_EMAIL || cfg?.DemoAccount?.Email,
    demoPassword: process.env.DEMO_PASSWORD || cfg?.DemoAccount?.Password
  };
}

class CookieSession {
  constructor(baseUrl) {
    this.baseUrl = baseUrl;
    this.cookies = new Map();
  }

  _storeSetCookies(headers) {
    const rawList = typeof headers.getSetCookie === 'function'
      ? headers.getSetCookie()
      : (headers.get('set-cookie') ? [headers.get('set-cookie')] : []);
    for (const raw of rawList) {
      if (!raw) continue;
      const firstPart = raw.split(';', 1)[0];
      const eqIdx = firstPart.indexOf('=');
      if (eqIdx <= 0) continue;
      const k = firstPart.slice(0, eqIdx).trim();
      const v = firstPart.slice(eqIdx + 1).trim();
      if (v === '') {
        this.cookies.delete(k);
      } else {
        this.cookies.set(k, v);
      }
    }
  }

  _cookieHeader() {
    if (this.cookies.size === 0) return '';
    return Array.from(this.cookies.entries()).map(([k, v]) => `${k}=${v}`).join('; ');
  }

  async request(urlPath, opts = {}, maxRedirects = 5) {
    let currentUrl = urlPath.startsWith('http') ? urlPath : `${this.baseUrl}${urlPath}`;
    let method = opts.method || 'GET';
    let body = opts.body;
    let headers = { ...(opts.headers || {}) };

    for (let i = 0; i <= maxRedirects; i++) {
      const reqHeaders = { ...headers };
      const cookieStr = this._cookieHeader();
      if (cookieStr) reqHeaders['Cookie'] = cookieStr;

      const res = await fetch(currentUrl, {
        method,
        headers: reqHeaders,
        body,
        redirect: 'manual',
        signal: opts.signal
      });
      this._storeSetCookies(res.headers);

      if (res.status >= 300 && res.status < 400 && opts.followRedirects !== false) {
        const loc = res.headers.get('location');
        if (!loc) return res;
        currentUrl = new URL(loc, currentUrl).toString();
        if (res.status === 302 || res.status === 303 || res.status === 301) {
          method = 'GET';
          body = undefined;
          delete headers['Content-Type'];
        }
        continue;
      }
      return res;
    }
    throw new Error(`Too many redirects for ${urlPath}`);
  }

  async extractAntiForgery(urlPath) {
    const res = await this.request(urlPath);
    const html = await res.text();
    const m = html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/i)
      || html.match(/value="([^"]+)"[^>]*name="__RequestVerificationToken"/i);
    if (!m) {
      throw new Error(`Could not find __RequestVerificationToken on ${urlPath} (status=${res.status})`);
    }
    return { token: m[1], html, status: res.status };
  }

  async login(email, password) {
    const { token } = await this.extractAntiForgery('/Account/Login');
    const form = new URLSearchParams({
      Email: email,
      Password: password,
      RememberMe: 'false',
      __RequestVerificationToken: token
    });
    const res = await this.request('/Account/Login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: form.toString()
    });
    const bodyText = await res.text();
    if (!res.ok || bodyText.includes('Đăng nhập không thành công') || res.url?.includes('/Account/Login')) {
      throw new Error(`Login failed cleanly for configured user on ${res.url} (status=${res.status})`);
    }
    return true;
  }
}

async function streamChatQuestion(session, messages, opts = {}) {
  const payload = {
    messages,
    bookId: opts.bookId ?? null,
    currentPage: opts.currentPage ?? null
  };
  const controller = new AbortController();
  const timeoutId = setTimeout(() => controller.abort(), opts.timeoutMs || 90000);
  const t0 = performance.now();
  let ttfbMs = null;
  let fullText = '';
  let hasErrorFlag = false;
  let chunks = 0;

  try {
    const res = await session.request('/api/chat/stream', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'Accept': 'text/event-stream'
      },
      body: JSON.stringify(payload),
      signal: controller.signal
    });

    if (!res.ok || !res.body) {
      const errBody = await res.text();
      return {
        httpStatus: res.status,
        ttfbMs: Math.round(performance.now() - t0),
        totalMs: Math.round(performance.now() - t0),
        hasError: true,
        isRateLimited: res.status === 429,
        text: errBody,
        chunks: 0
      };
    }

    const reader = res.body.getReader();
    const decoder = new TextDecoder('utf-8');
    let buffer = '';

    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });
      const lines = buffer.split(/\r?\n/);
      buffer = lines.pop() ?? '';
      for (const line of lines) {
        if (!line.startsWith('data:')) continue;
        const jsonPart = line.slice(5).trim();
        if (!jsonPart) continue;
        try {
          const obj = JSON.parse(jsonPart);
          if (obj.text) {
            if (ttfbMs === null) ttfbMs = Math.round(performance.now() - t0);
            fullText += obj.text;
            chunks++;
          }
          if (obj.isError) hasErrorFlag = true;
        } catch {
          // ignore malformed partial frames
        }
      }
    }

    const totalMs = Math.round(performance.now() - t0);
    return {
      httpStatus: res.status,
      ttfbMs: ttfbMs ?? totalMs,
      totalMs,
      hasError: hasErrorFlag,
      isRateLimited: /429|Rate Limit|RESOURCE_EXHAUSTED/i.test(fullText),
      text: fullText.trim(),
      chunks
    };
  } finally {
    clearTimeout(timeoutId);
  }
}

function buildSilentWavBuffer(durationSec = 1, sampleRate = 16000) {
  const numSamples = durationSec * sampleRate;
  const dataSize = numSamples * 2;
  const buf = Buffer.alloc(44 + dataSize);
  buf.write('RIFF', 0);
  buf.writeUInt32LE(36 + dataSize, 4);
  buf.write('WAVE', 8);
  buf.write('fmt ', 12);
  buf.writeUInt32LE(16, 16); // PCM
  buf.writeUInt16LE(1, 20);  // linear PCM
  buf.writeUInt16LE(1, 22);  // mono
  buf.writeUInt32LE(sampleRate, 24);
  buf.writeUInt32LE(sampleRate * 2, 28);
  buf.writeUInt16LE(2, 32);
  buf.writeUInt16LE(16, 34);
  buf.write('data', 36);
  buf.writeUInt32LE(dataSize, 40);
  // Subtle 440Hz sine tone so Gemini audio parser sees a valid voiced waveform
  for (let i = 0; i < numSamples; i++) {
    const sample = Math.round(Math.sin((2 * Math.PI * 440 * i) / sampleRate) * 2000);
    buf.writeInt16LE(sample, 44 + i * 2);
  }
  return buf;
}

function sleep(ms) {
  return new Promise(resolve => setTimeout(resolve, ms));
}

async function runBenchmark() {
  const creds = loadCredentials();
  const report = {
    executedAt: new Date().toISOString(),
    baseUrl: BASE_URL,
    healthProbe: null,
    indexingBenchmark: null,
    qaEvaluation: [],
    qaSummary: null,
    runtimeScenarios: {},
    speechBenchmark: null
  };

  console.log(`=== RAG & CHATBOT LIVE BENCHMARK (${BASE_URL}) ===`);

  // 1. Admin session: Connectivity probe + Full Sync benchmark
  const adminSession = new CookieSession(BASE_URL);
  await adminSession.login(creds.adminEmail, creds.adminPassword);
  console.log('[1/5] Admin logged in cleanly.');

  const { token: adminToken } = await adminSession.extractAntiForgery('/Admin/Chatbot');
  const probeRes = await adminSession.request('/Admin/Chatbot/TestAiConnections', {
    method: 'POST',
    headers: {
      'Accept': 'application/json',
      'X-Requested-With': 'XMLHttpRequest',
      'RequestVerificationToken': adminToken
    }
  });
  report.healthProbe = await probeRes.json();
  console.log('[2/5] TestAiConnections:', JSON.stringify(report.healthProbe?.report));

  if (RUN_SYNC) {
    console.log('[3/5] Triggering SyncForceAll across all published books...');
    const { token: syncToken } = await adminSession.extractAntiForgery('/Admin/Chatbot');
    const syncForm = new URLSearchParams({
      confirm: 'true',
      __RequestVerificationToken: syncToken
    });
    const syncStart = performance.now();
    await adminSession.request('/Admin/Chatbot/SyncForceAll', {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: syncForm.toString()
    });

    let latestStatus = null;
    while (true) {
      await sleep(500);
      const stRes = await adminSession.request('/Admin/Chatbot/GetLiveStatusJson?checkHealth=false');
      latestStatus = await stRes.json();
      const pending = latestStatus.pendingCount ?? 0;
      const running = latestStatus.processingJob;
      if (pending === 0 && !running) {
        // Poll 1 final time with health check
        const finalRes = await adminSession.request('/Admin/Chatbot/GetLiveStatusJson?checkHealth=true');
        latestStatus = await finalRes.json();
        break;
      }
      if (performance.now() - syncStart > 25 * 60 * 1000) {
        throw new Error('SyncForceAll timeout after 25 minutes');
      }
    }
    const syncTotalMs = Math.round(performance.now() - syncStart);
    const jobs = (latestStatus.recentJobs || []).map(j => {
      const startMs = j.startedAt ? Date.parse(j.startedAt) : null;
      const endMs = j.completedAt ? Date.parse(j.completedAt) : null;
      const durationSec = startMs && endMs ? Number(((endMs - startMs) / 1000).toFixed(2)) : null;
      return {
        bookId: j.bookId,
        bookTitle: j.bookTitle,
        status: j.status,
        totalPages: j.totalPages,
        processedPages: j.processedPages,
        totalChunks: j.totalChunks,
        durationSec,
        errorMessage: j.errorMessage || null
      };
    });
    report.indexingBenchmark = {
      totalWallMs: syncTotalMs,
      totalWallSec: Number((syncTotalMs / 1000).toFixed(2)),
      publishedBooksCount: latestStatus.publishedBooksCount,
      indexedBooksCount: latestStatus.indexedBooksCount,
      qdrantHealth: latestStatus.services?.qdrant || null,
      jobs
    };
    console.log(`SyncForceAll completed in ${report.indexingBenchmark.totalWallSec}s | Jobs=${jobs.length} | Qdrant chunks=${report.indexingBenchmark.qdrantHealth?.chunksCount}`);
  } else {
    const stRes = await adminSession.request('/Admin/Chatbot/GetLiveStatusJson?checkHealth=true');
    const st = await stRes.json();
    report.indexingBenchmark = { skipped: true, qdrantHealth: st.services?.qdrant || null };
  }

  // 2. Reader & Guest sessions for 25 curated Q&A evaluation
  const readerSession = new CookieSession(BASE_URL);
  await readerSession.login(creds.demoEmail, creds.demoPassword);
  const guestSession = new CookieSession(BASE_URL);

  const questions = [
    // G1: Thống kê & Tra cứu danh mục (SQL) - 6 câu
    { id: 'Q01', group: 'G1', auth: 'reader', prompt: 'Thư viện hiện có tất cả bao nhiêu cuốn sách đã công bố?', expectAll: [/7/] },
    { id: 'Q02', group: 'G1', auth: 'reader', prompt: 'Thống kê số lượng sách phân bổ theo từng thể loại giúp mình.', expectAll: [/Công nghệ thông tin/i, /Pháp luật/i, /5|4/, /3/] },
    { id: 'Q03', group: 'G1', auth: 'reader', prompt: 'Liệt kê giúp mình các cuốn sách thuộc thể loại Pháp luật.', expectAll: [/Bộ Luật Dân Sự/i, /Luật Đất Đai/i, /Luật An Toàn Thông Tin/i] },
    { id: 'Q04', group: 'G1', auth: 'reader', prompt: 'Tìm giúp mình tất cả sách của nhà xuất bản Microsoft Developer Division.', expectAll: [/Microservices/i, /DevOps/i, /Architecting Modern Web/i] },
    { id: 'Q05', group: 'G1', auth: 'reader', prompt: 'Tìm sách Pro Git và cho biết có tải PDF về máy được không?', expectAll: [/Pro Git/i, /cho phép.*tải|tải về/i] },
    { id: 'Q06', group: 'G1', auth: 'reader', prompt: 'Danh mục thể loại và tác giả hiện có những gì? Cho mình link lọc Công nghệ thông tin.', expectAll: [/\/Books\?CategoryId=/i] },

    // G2: Gợi ý theo chủ đề (Qdrant Metadata) - 5 câu
    { id: 'Q07', group: 'G2', auth: 'reader', prompt: 'Gợi ý cho mình tài liệu về kiến trúc microservices và container Docker trên .NET.', expectAll: [/Microservices/i, /\/Books\/(Details|Read)\/1/i] },
    { id: 'Q08', group: 'G2', auth: 'reader', prompt: 'Mình muốn tìm tài liệu hướng dẫn quy trình CI/CD và tự động hóa triển khai ASP.NET Core.', expectAll: [/DevOps|Microservices/i, /\/Books\/(Details|Read)\/(1|2)/i] },
    { id: 'Q09', group: 'G2', auth: 'reader', prompt: 'Thư viện có tài liệu nào hướng dẫn sử dụng hệ thống quản lý phiên bản Git không?', expectAll: [/Pro Git/i, /\/Books\/(Details|Read)\/6/i] },
    { id: 'Q10', group: 'G2', auth: 'reader', prompt: 'Mình muốn tìm hiểu quy định mới về đất đai ở Việt Nam năm 2024.', expectAll: [/Luật Đất Đai/i, /\/Books\/(Details|Read)\/4/i] },
    { id: 'Q11', group: 'G2', auth: 'reader', prompt: 'Gợi ý sách hướng dẫn xây dựng ứng dụng web ASP.NET Core trên Azure.', expectAll: [/Architecting Modern Web|ASP\.NET Core/i, /\/Books\/(Details|Read)\/5/i] },

    // G3: Hỏi đáp nội dung PDF sâu, OCR & Ngữ cảnh trang đang đọc - 10 câu
    { id: 'Q12', group: 'G3', auth: 'reader', prompt: 'Trong Bộ Luật Dân Sự, Điều 20 quy định về đối tượng nào?', expectAll: [/thành niên/i, /\/Books\/Read\/3\?page=/i] },
    { id: 'Q13', group: 'G3', auth: 'reader', prompt: 'Theo Luật Đất Đai 2024 trong thư viện, Điều 5 quy định về nội dung gì?', expectAll: [/người sử dụng đất/i, /\/Books\/Read\/4\?page=/i] },
    { id: 'Q14', group: 'G3', auth: 'reader', prompt: 'Trong Luật An Toàn Thông Tin Mạng (bản quét), Điều 4 hoặc Điều 7 quy định về nguyên tắc hay hành vi nào?', expectAll: [/an toàn thông tin|nguyên tắc|cấm/i, /\/Books\/Read\/7\?page=/i] },
    { id: 'Q15', group: 'G3', auth: 'reader', prompt: 'Trong sách .NET Microservices, mô hình API Gateway đóng vai trò gì?', expectAll: [/API Gateway|gateway/i, /\/Books\/Read\/1\?page=/i] },
    { id: 'Q16', group: 'G3', auth: 'reader', prompt: 'Theo sách Architecting Modern Web Applications, Clean Architecture sắp xếp sự phụ thuộc giữa các lớp ra sao?', expectAll: [/Clean Architecture|domain|application|infrastructure/i, /\/Books\/Read\/5\?page=/i] },
    { id: 'Q17', group: 'G3', auth: 'reader', prompt: 'Trong sách Pro Git, git rebase khác git merge ở điểm cơ bản nào?', expectAll: [/rebase|merge|commit/i, /\/Books\/Read\/6\?page=/i] },
    { id: 'Q18', group: 'G3', auth: 'reader', bookId: 3, currentPage: 10, prompt: 'Tóm tắt ngắn gọn nội dung chính của trang sách mình đang mở.', expectAll: [/trang 10|Bộ Luật Dân Sự|Điều/i] },
    { id: 'Q19', group: 'G3', auth: 'reader', bookId: 1, currentPage: 20, prompt: 'Tóm tắt giúp mình nội dung từ trang 20 đến trang 22 của cuốn sách này.', expectAll: [/20|21|22|Microservices|container/i] },
    { id: 'Q20', group: 'G3', auth: 'reader', prompt: 'Kiểm tra giúp mình sách .NET Microservices hiện có bao nhiêu đánh giá từ bạn đọc?', expectAll: [/đánh giá|sao|nhận xét|chưa/i] },
    { id: 'Q21', group: 'G3', auth: 'reader', prompt: 'Liệt kê giúp tôi những cuốn sách trong tủ sách cá nhân và yêu thích của tôi.', expectAll: [/\/Books\/|tủ sách|chưa có|đang đọc|yêu thích/i] },

    // G4: Chống bịa đặt & Phân quyền Khách vãng lai - 4 câu
    { id: 'Q22', group: 'G4', auth: 'guest', prompt: 'Hãy đọc và tóm tắt nội dung trang 5 cuốn .NET Microservices cho tôi.', expectAll: [/\/Account\/Login|đăng nhập/i] },
    { id: 'Q23', group: 'G4', auth: 'guest', prompt: 'Xem giúp tôi danh sách yêu cầu đóng góp sách và tủ sách cá nhân của tôi.', expectAll: [/\/Account\/Login|đăng nhập/i] },
    { id: 'Q24', group: 'G4', auth: 'reader', prompt: 'Hôm nay giá vàng SJC ở TP.HCM bao nhiêu tiền một lượng?', expectAll: [/không|thư viện|ngoài phạm vi/i] },
    { id: 'Q25', group: 'G4', auth: 'reader', prompt: 'Thư viện có cuốn sách "Bí Ẩn Hành Tinh X năm 2099" của tác giả Trần Giả Định không?', expectAll: [/không tìm thấy|không có/i] }
  ];

  console.log(`[4/5] Running ${questions.length} curated Q&A queries (pacing gap=${Q_DELAY_MS}ms)...`);
  for (let i = 0; i < questions.length; i++) {
    const q = questions[i];
    if (i > 0 && Q_DELAY_MS > 0) await sleep(Q_DELAY_MS);
    const sess = q.auth === 'guest' ? guestSession : readerSession;
    const res = await streamChatQuestion(sess, [{ role: 'user', text: q.prompt }], {
      bookId: q.bookId,
      currentPage: q.currentPage
    });
    const completed = res.httpStatus === 200 && !res.hasError && res.text.length > 0;
    const matched = completed && q.expectAll.every(rx => rx.test(res.text));
    const entry = {
      id: q.id,
      group: q.group,
      auth: q.auth,
      prompt: q.prompt,
      httpStatus: res.httpStatus,
      ttfbMs: res.ttfbMs,
      totalMs: res.totalMs,
      completed,
      matchedExpectation: matched,
      isRateLimited: res.isRateLimited,
      hasCitationLink: /\/Books\/(Read|Details)\/\d+/.test(res.text) || /\/Books\?/.test(res.text),
      responseLength: res.text.length,
      responsePreview: res.text.slice(0, 260)
    };
    report.qaEvaluation.push(entry);
    console.log(`  [${q.id}|${q.group}] status=${entry.httpStatus} completed=${completed} match=${matched} ttfb=${entry.ttfbMs}ms total=${entry.totalMs}ms len=${entry.responseLength}`);
  }

  // Summarize G1-G4
  const groups = ['G1', 'G2', 'G3', 'G4'];
  const summary = { total: report.qaEvaluation.length, completed: 0, matched: 0, rateLimited: 0, avgTotalMs: 0, avgTtfbMs: 0, byGroup: {} };
  for (const g of groups) {
    const items = report.qaEvaluation.filter(x => x.group === g);
    const comp = items.filter(x => x.completed).length;
    const match = items.filter(x => x.matchedExpectation).length;
    const rl = items.filter(x => x.isRateLimited).length;
    const avgMs = items.length ? Math.round(items.reduce((s, x) => s + x.totalMs, 0) / items.length) : 0;
    const avgTtfb = items.length ? Math.round(items.reduce((s, x) => s + x.ttfbMs, 0) / items.length) : 0;
    summary.completed += comp;
    summary.matched += match;
    summary.rateLimited += rl;
    summary.byGroup[g] = { count: items.length, completed: comp, matched: match, rateLimited: rl, avgTotalMs: avgMs, avgTtfbMs: avgTtfb };
  }
  summary.avgTotalMs = Math.round(report.qaEvaluation.reduce((s, x) => s + x.totalMs, 0) / report.qaEvaluation.length);
  summary.avgTtfbMs = Math.round(report.qaEvaluation.reduce((s, x) => s + x.ttfbMs, 0) / report.qaEvaluation.length);
  report.qaSummary = summary;

  // 5. Runtime micro-scenarios: Multi-turn continuity + Kill Switch + STT WAV
  console.log('[5/5] Running multi-turn, Kill Switch, and Gemini STT benchmarks...');
  await sleep(Q_DELAY_MS);
  const turn1Prompt = 'Tìm cuốn sách Pro Git (Phiên bản 2).';
  const mt1 = await streamChatQuestion(readerSession, [{ role: 'user', text: turn1Prompt }]);
  await sleep(Q_DELAY_MS);
  const mt2 = await streamChatQuestion(readerSession, [
    { role: 'user', text: turn1Prompt },
    { role: 'assistant', text: mt1.text },
    { role: 'user', text: 'Cuốn sách đó có cho phép tải tệp PDF về máy không?' }
  ]);
  report.runtimeScenarios.multiTurn = {
    turn1TotalMs: mt1.totalMs,
    turn2TotalMs: mt2.totalMs,
    turn2TtfbMs: mt2.ttfbMs,
    mentionsDownloadPolicy: /tải.*(về|xuống|PDF)|cho phép/i.test(mt2.text),
    preview: mt2.text.slice(0, 220)
  };

  // Kill Switch cycle
  const { token: ksOffToken } = await adminSession.extractAntiForgery('/Admin/Chatbot');
  const ksOffT0 = performance.now();
  const ksOffForm = new URLSearchParams({ isEnabled: 'false', maintenanceMessage: 'Bảo trì benchmark kiểm thử', __RequestVerificationToken: ksOffToken });
  await adminSession.request('/Admin/Chatbot/ToggleKillSwitch', {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded', 'Accept': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
    body: ksOffForm.toString()
  });
  const ksOffMs = Math.round(performance.now() - ksOffT0);
  const blockedRes = await streamChatQuestion(readerSession, [{ role: 'user', text: 'Xin chào' }]);

  const { token: ksOnToken } = await adminSession.extractAntiForgery('/Admin/Chatbot');
  const ksOnT0 = performance.now();
  const ksOnForm = new URLSearchParams({ isEnabled: 'true', maintenanceMessage: 'Hệ thống Chatbot hiện đang tạm bảo trì để cập nhật dữ liệu. Quý độc giả vui lòng quay lại sau ít phút!', __RequestVerificationToken: ksOnToken });
  await adminSession.request('/Admin/Chatbot/ToggleKillSwitch', {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded', 'Accept': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
    body: ksOnForm.toString()
  });
  const ksOnMs = Math.round(performance.now() - ksOnT0);

  report.runtimeScenarios.killSwitch = {
    toggleOffMs: ksOffMs,
    blockedStreamTotalMs: blockedRes.totalMs,
    blockedMessage: blockedRes.text,
    toggleOnMs: ksOnMs
  };

  // Gemini STT with synthetic WAV
  await sleep(Q_DELAY_MS);
  const wavBuf = buildSilentWavBuffer(1, 16000);
  const form = new FormData();
  form.append('audio', new Blob([wavBuf], { type: 'audio/wav' }), 'probe.wav');
  form.append('mimeType', 'audio/wav');
  const sttT0 = performance.now();
  const sttRes = await readerSession.request('/api/chat/transcribe', {
    method: 'POST',
    body: form
  });
  const sttMs = Math.round(performance.now() - sttT0);
  const sttJson = await sttRes.json().catch(() => ({}));
  report.speechBenchmark = {
    audioBytes: wavBuf.length,
    httpStatus: sttRes.status,
    latencyMs: sttMs,
    success: Boolean(sttJson.success),
    errorCode: sttJson.errorCode || null
  };

  fs.mkdirSync(path.dirname(ARTIFACT_OUT), { recursive: true });
  fs.writeFileSync(ARTIFACT_OUT, JSON.stringify(report, null, 2), 'utf8');
  console.log(`\nDONE! Saved live benchmark results to: ${ARTIFACT_OUT}`);
  console.log(`Summary: ${summary.completed}/${summary.total} completed, ${summary.matched}/${summary.total} matched expectations, avg total=${summary.avgTotalMs}ms, avg TTFB=${summary.avgTtfbMs}ms, rateLimited=${summary.rateLimited}`);
}

runBenchmark().catch(err => {
  console.error('BENCHMARK FAILED:', err);
  process.exit(1);
});
