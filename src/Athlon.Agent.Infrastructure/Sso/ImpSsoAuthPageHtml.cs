namespace Athlon.Agent.Infrastructure.Sso;

internal static class ImpSsoAuthPageHtml
{
    public static string Build(string completePath) => $$"""
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <title>灵枢 · SSO 登录</title>
          <style>
            :root {
              --bg: #F1F5F9;
              --chrome: #FFFFFF;
              --panel: #F8FAFC;
              --border: #E2E8F0;
              --text: #0F172A;
              --text-secondary: #475569;
              --subtle: #64748B;
              --accent: #6366F1;
              --accent-glow: rgba(99, 102, 241, 0.14);
              --success: #16A34A;
              --success-bg: #F0FDF4;
              --danger: #E11D48;
              --danger-bg: #FFF1F2;
            }

            * { box-sizing: border-box; margin: 0; padding: 0; }

            body {
              min-height: 100vh;
              display: flex;
              align-items: center;
              justify-content: center;
              padding: 24px;
              font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, "Helvetica Neue", Arial, sans-serif;
              background: var(--bg);
              color: var(--text);
              -webkit-font-smoothing: antialiased;
            }

            body::before {
              content: "";
              position: fixed;
              inset: 0;
              background:
                linear-gradient(180deg, #F4F8FF 0%, var(--bg) 45%, #E8EDF4 100%),
                radial-gradient(ellipse 60% 50% at 50% -10%, var(--accent-glow), transparent 70%),
                radial-gradient(ellipse 40% 30% at 80% 100%, rgba(99, 102, 241, 0.06), transparent 60%);
              pointer-events: none;
            }

            .card {
              position: relative;
              width: 100%;
              max-width: 420px;
              background: var(--chrome);
              border: 1px solid var(--border);
              border-radius: 16px;
              padding: 40px 32px 32px;
              text-align: center;
              box-shadow: 0 8px 32px rgba(15, 23, 42, 0.08), 0 1px 2px rgba(15, 23, 42, 0.04);
              animation: fadeIn 0.4s ease-out;
            }

            @keyframes fadeIn {
              from { opacity: 0; transform: translateY(12px); }
              to { opacity: 1; transform: translateY(0); }
            }

            .logo {
              width: 64px;
              height: 64px;
              margin: 0 auto 16px;
              border-radius: 14px;
              overflow: hidden;
              box-shadow: 0 6px 20px rgba(3, 105, 161, 0.18);
            }

            .logo img { display: block; width: 100%; height: 100%; object-fit: cover; }

            .brand {
              font-size: 20px;
              font-weight: 600;
              letter-spacing: -0.02em;
              color: var(--text);
            }

            .tagline {
              margin-top: 6px;
              font-size: 13px;
              color: var(--subtle);
            }

            .divider {
              height: 1px;
              background: var(--border);
              margin: 28px 0;
            }

            .state-panel {
              min-height: 120px;
              display: flex;
              flex-direction: column;
              align-items: center;
              justify-content: center;
              gap: 14px;
            }

            .state-panel[hidden] { display: none !important; }

            .spinner {
              width: 36px;
              height: 36px;
              border: 3px solid #E2E8F0;
              border-top-color: var(--accent);
              border-radius: 50%;
              animation: spin 0.8s linear infinite;
            }

            @keyframes spin { to { transform: rotate(360deg); } }

            .state-title {
              font-size: 16px;
              font-weight: 600;
              color: var(--text);
            }

            .state-desc {
              font-size: 13px;
              line-height: 1.6;
              color: var(--text-secondary);
              max-width: 300px;
            }

            .close-hint {
              margin-top: -6px;
              font-size: 12px;
              color: var(--subtle);
            }

            .icon-circle {
              width: 52px;
              height: 52px;
              border-radius: 50%;
              display: flex;
              align-items: center;
              justify-content: center;
            }

            .icon-circle.success {
              background: var(--success-bg);
              color: var(--success);
              border: 1px solid #BBF7D0;
            }

            .icon-circle.error {
              background: var(--danger-bg);
              color: var(--danger);
              border: 1px solid #FECDD3;
            }

            .icon-circle svg { width: 26px; height: 26px; }

            .footer {
              margin-top: 24px;
              font-size: 11px;
              color: var(--subtle);
            }
          </style>
        </head>
        <body>
          <div class="card">
            <div class="logo" aria-hidden="true">
              <img src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAIAAAACACAYAAADDPmHLAAAACXBIWXMAAAPoAAAD6AG1e1JrAAAWGElEQVR4nO2dB5AURRSG9w4MmAPmnC1BLSNmUcEcAANmSzFnBQVzzpYBxVLMOWNW1MIsYsCcA+YABgwgqNy19XXtP/V2bvbYuw0zezOvamr39mZne/r9/frlybmMUk25uAeQUbyUASDllAEg5ZQBIOWUASDllAEg5ZQBIOWUASDllAEg5ZQBIOWUASDllAEg5ZQBIOWUASDllAEg5VTXAGhqavKHqLm52U2bNs0fvNf/9RmHPT+jOgMATOXQ+3Lov//+y8BQDwDQStZ70b///us++eQT98gjj7gLLrjAHXvssW7AgAHu0EMPdQcddJDr37+/23PPPd0BBxzgBg4c6M8ZMWKE+/LLL70kyKgOABBe5VOnTnWPP/64GzRokGfs8ssv77p06eIaGhpcLpcr6Zhllllcjx493AknnOA+/PDDyN9JEyUSAFbMf/fdd55R7777rhs8eLCba665PCPDTO/UqZObaaaZ/MH71kDB/3nt37+//5006wWJBcDvv//uXn31VTd06FC39dZbu65duwYMbGxsdJ07d/bHDDPM0ILZ/D3nnHO6tdZay+2www5+e9hxxx3dFlts4ZZZZhm36KKLuplnntmttNJK7o8//gh+s5Ljrxepkkvifj9x4kR3zz33uEMOOcQtsMACBSsX5utVnwOCnj17uiOPPNJde+21bvTo0e6bb74JrAJL//zzj5swYYL76quv3BdffOF1iUqQrI1SP08KJQYATNRff/3lmXP11Ve7hRZaKFjNMFuMt6t9tdVWc+ecc47fHlq7rszCSq/K5giASVdBgoV/L4lSIREAYFXCKER+r169gtUdteIBAKIcZRBTLsoHIPs/asIFhHIBMS0PKggp8sorr3gdZbPNNnPLLbecm3/++f3WhUVy1113uT///DP4/SRR7ABg1X/++efuqaeect27dy9gvFa/Vvyuu+7qxowZE6w6Mb2WSlyTcT5NnjzZ6ygrr7xywTjDB7rK+uuv70aOHBmMOykUKwCmTJnixo8f74YPH+7NOauhw3y933jjjd2DDz44XdFbbZqW/01eb7rpJq9ERlkkYYUUAPB+wQUXdPfdd19wD6kGwN9//+1+++03z/wZZ5yxgOHa83l/8sknJ0Khmpb/3Y8++shtuummBYxnrCihxx13nLvhhhvcAw884K666irva1hnnXUCKcDrEkss4V566aXgflIJAPZMNP1LL700EPV2MnmdbbbZ3Pnnnx8745uNJ/LOO+8M/BCAlte5557b3XjjjcG59nsQesqQIUMCa4VXnFjh81MDACYELfm6664LGC7mSwJg+j3//PMtlK04mX/uuecG4xXzDzvsMPfrr78G53JvHIxZrwIuvghtC6uvvro3Q5MgBWoKAO3dePYWW2yxghUv5nfr1s29+OKL/vw47edmw3z8CxqjVvExxxwTALM1kOoa3377beDMQrqNHTu24P8dHgCaoB9//NGtscYaBUwXCLACxHxr4sVBTXnGHH744cFYtY/vvvvuwTmlMFDnYMXwfdzVmLz2f6kAAFr/0UcfXaAUifkEaD744INETEpT/vdPPPHEFszfYIMN2mzTC8yXXXZZIAE+++yzgt/q0ADQRKH9Eo2zHj7eL7vssu7jjz9OxIRMy287aPNivnSU2WefvV0gFQDwcHIdnERYQElQBKsOAN0gZl+/fv1aTCpBmSuuuCKYpDgnpCnP1HfeeSfQ9q2SCijao5vo3qRIrrnmmm7SpEnpAIAm9dlnnw0UKLv6SdpIwmpozv82bukNN9wwAKr0lN12263gftpC+s5+++3nr8UrXkT7ux0eAJhMVvHTQdTPnhcXNeV/H8dTWEohDZQ80tZx2ngBFg7XGzZsWLuuVXcA0M0Tml1yySVbrH4UKlacPTcOasoz4oknnghc0tYziRnYXrNU137vvfeC/X/UqFFeIU4CVRUAmjAm1vrG9f7pp58uOC8Oas4Dj1xBonjhfR+G8T97bnv2/0suucRfj2ghga9USYAnn3wy8J7JnNpyyy0rluFb7vimTJni9t1334ItSuNk62ovSHV9GL3uuuv665100klu3LhxBf/vsAAQwomchcU/JlHcq78pPz5EshX91kJ5++23C84tRwKSxPr+++9XLAsp0QAQuvH7s9rt6kqCI0TjmzBhgo/VW6eUVv/OO+9c1hj1GySGcL1TTjmlrOvVJQBIjSIh00bQ1ltvvWAVxCEGLTjPPPPMAuZb5e/WW29tt5TSd7ByuNbCCy/sV3+SmF8TAPzyyy/BChMAKN6A4k6WHDVqVEHuoWX+4osv7sFr76VU0vlkOxH543pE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" alt="" width="64" height="64" />
            </div>
            <div class="brand">灵枢</div>
            <div class="tagline">AI coding agent for your workspace.</div>

            <div class="divider"></div>

            <div id="state-loading" class="state-panel">
              <div class="spinner" role="status" aria-label="加载中"></div>
              <div class="state-title">正在完成登录验证</div>
              <div class="state-desc">请稍候，正在与 IMP 验证您的身份…</div>
            </div>

            <div id="state-success" class="state-panel" hidden>
              <div class="icon-circle success" aria-hidden="true">
                <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round">
                  <polyline points="20 6 9 17 4 12"/>
                </svg>
              </div>
              <div class="state-title">登录成功</div>
              <div id="success-message" class="state-desc">身份验证已完成，页面将在 <span id="success-countdown">3</span> 秒后自动关闭。</div>
              <div id="success-close-hint" class="close-hint" hidden>如果浏览器阻止自动关闭，请手动关闭当前标签页。</div>
            </div>

            <div id="state-error" class="state-panel" hidden>
              <div class="icon-circle error" aria-hidden="true">
                <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round">
                  <line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/>
                </svg>
              </div>
              <div class="state-title">登录失败</div>
              <div id="error-message" class="state-desc">验证未通过，请返回应用重新登录。</div>
            </div>

            <div class="footer">Powered by 灵枢 · IMP SSO</div>
          </div>

          <script>
          (function () {
            var loading = document.getElementById('state-loading');
            var success = document.getElementById('state-success');
            var error = document.getElementById('state-error');
            var errorMessage = document.getElementById('error-message');
            var successMessage = document.getElementById('success-message');
            var successCountdown = document.getElementById('success-countdown');
            var successCloseHint = document.getElementById('success-close-hint');

            function showState(state, message) {
              loading.hidden = state !== 'loading';
              success.hidden = state !== 'success';
              error.hidden = state !== 'error';
              if (message && errorMessage) {
                errorMessage.textContent = message;
              }
            }

            function showCloseBlocked() {
              if (window.closed) {
                return;
              }
              if (successMessage) {
                successMessage.textContent = '身份验证已完成。浏览器已阻止自动关闭。';
              }
              if (successCloseHint) {
                successCloseHint.hidden = false;
              }
            }

            function closeWindow() {
              try {
                window.open('', '_self', '');
              } catch (e) {
                // ignored
              }

              try {
                window.close();
              } catch (e) {
                // ignored
              }

              setTimeout(function () {
                if (window.closed) {
                  return;
                }
                try {
                  window.close();
                } catch (e) {
                  // ignored
                }
                setTimeout(showCloseBlocked, 500);
              }, 150);
            }

            function startAutoCloseCountdown(seconds) {
              var remaining = seconds;
              if (successCountdown) {
                successCountdown.textContent = String(remaining);
              }

              var timer = setInterval(function () {
                remaining -= 1;
                if (successCountdown) {
                  successCountdown.textContent = String(Math.max(remaining, 0));
                }
                if (remaining <= 0) {
                  clearInterval(timer);
                  closeWindow();
                }
              }, 1000);
            }

            var hash = window.location.hash || '';
            if (hash.indexOf('#/?') === 0) hash = hash.substring(3);
            else if (hash.indexOf('#/') === 0) hash = hash.substring(2);
            else if (hash.charAt(0) === '#') hash = hash.substring(1);

            var params = new URLSearchParams(hash);
            var payload = {
              appId: params.get('appId'),
              userId: params.get('userId'),
              locale: params.get('locale'),
              token: params.get('token'),
              role: params.get('role'),
              depname: params.get('depname'),
              channel_type: params.get('channel_type'),
              msg: params.get('msg')
            };

            if (!payload.token) {
              var msg = payload.msg
                ? 'IMP 返回：' + payload.msg
                : '未收到登录凭证，请返回应用重新登录。';
              showState('error', msg);
              return;
            }

            fetch('{{completePath}}', {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify(payload)
            })
            .then(function (r) {
              return r.json().then(function (data) {
                return { ok: r.ok, data: data };
              });
            })
            .then(function (result) {
              if (result.data && result.data.ok === true) {
                showState('success');
                startAutoCloseCountdown(3);
                return;
              }
              var msg = (result.data && result.data.message)
                ? result.data.message
                : '验证未通过，请返回应用重新登录。';
              showState('error', msg);
            })
            .catch(function () {
              showState('error', '无法连接本地验证服务，请关闭此页面并在应用中重试。');
            });
          })();
          </script>
        </body>
        </html>
        """;
}
