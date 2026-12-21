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
              <img src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAYAAACqaXHeAAARjklEQVR42tWbeZQcVb3HP/fequq9eyZDyAokIXuCQZEoiAYIIEZ4j6g88An6yAEFRJRFdtTwMEeOKPF5UAEVRHBBFtlJAAEJZIGASchCEiAbW5LZZ7q7tnvfH9Xd6Z4JOD0TMNY5dU53T01V/b73t3x/v/v7Ceo7xK5zhmCvOp4xQPW5Rw8BKP59DlV65z4J1pebheUvmX1GjzfGTDLokWgRQ6D7+rAP4DDRs6UvhNyGCV7tatm8rkoDat69XgDKfzPJwQcMlVp8zRi+BEwTQtp747IbowMQqwXinhB5a6Fl47YqWUw9AEhAA6QGjT5PYK5GyH0NBoyhhKr5AExtABZaMlMhEAiMMS1GmOvyzZuuL8lSkemfASAB3dQ0IVPE+51AzDbGADoAIasc4V6pBKWF0SAtISTG6AXCK5ze1fXOjt2BIHbn5ZuaJqSKxn1UCPUpY4IAhNqLhX4fMEwghLIxeiWeM7Ora31zSY4KCNZuVj8savd2IeWnjAl9EHvU3oUQSCkRJa2NtAuMMZXfhIhM1hjQWleuqd8uhG1M6AuhPqId70/A8bscZ2S/oqe3TzcdcC6oG43RPrBHhJdSIqUgDDWe5+G5LgRh5E+kBCVBiOiVwhC0jr4rhR2LEYs5KCXR2qC17o8y+EJattbBlfmWzfOqo4OoNoXUkDGDja/XCGis0oj+B2MlMQbyhQJhoYidiDNy5AgmjD+QMaNHsf/++zFkcBMNjQ04jkMYhrS2tLKjuYVNm7bwxqYtrF+/kS1bt+F251HxOKlUEmPqBsIQwV0IQzPVbd+8qewPrKrVD4ynz5BSNkXhpJd51LXiQgg6OjoQCKZMmcgJs45j1mdnMnnKJJoac32+V1t7J+vXb2ThE0/xl3seYOXK1SjHJp1KEQRBPWEilEKmhNLfcOHyMgDVGiBTjaNeQIqDMUb3l/kpS1HIF/Bdl2OPOYpvf+sbHDnjCFLJOACBBt/3McaU7F7sJp5HvwshsCwLW0XX5Asu9z/wMPOum88rK14hM6gRYzR9dBGRXRnzWnerNRU2ehXBAZ3JjB6vbfNKye5Nf7y+ZVm0t7QyfvxY5v7gMk45+SQE4AUa3w+QUlQE6zu5MSWVN1i2RcySdHZ1c+XVP+TnN95COpupXNcnUxACE4SH5tu3LAekKq20VpmGI6SQX4liaP22r5Sio7mFE078HPff+3s+cejHKLo+fhBW/EG9wpejRjlyALhegBOLccKsY0il0jz88AJi8XhfAdBCSGkEz/mFthWAUjBDwmYdSzYeIxCzwIT1AmBZFh3NLcw586v84fabSCSSFIouSqmKP6h5C62rTlNZZWMMuuTgygL1/F8pJcYYXM/nyM8cRlt7J39/+lkS6SRG/zMQTAQA+kW/0P4szJBW1VvFIoWoT/uVUrS3tPKFk0/i1zfNx/dDQq2xLKuXKmutEUKSiPU9uha9AK01SqkarVBK4fkh115zBQsff4qNr71OPJHoU3QwhnhvIiTqJ/ZSSgr5PFOmTua3N/8fQaAJta6oa/kIwxDLtok70eM2bHyDVavX8samLWzb9iYtLa0Uiy6ObTOoaRDDhg1h7JhRTJkyiUkTxgJQcCMfUg2CHwSkkwnOO/dMvnnuhSRSyd2w/fcMi7tlgvXSOgLP54f/exW5bJrugttr5cMwJBl36OzKc+c993PXX/7K0hdforWlLSI9pftERMjsOi2LTDbD9EMO5pyz5/DF2Sfg+SHaQNkqpJRoY5j1uWNpGrIv+UIBpVRdzHFAsb67s5NPHXEYnz9+JkUv6CW81ppk3OGhRx/niquuZdXLK8GxSSSTZBtyNZS3CtMKRQ7CkCefeY4nF/6Nc88/mxuuv7YmhZFS4oeG4cOGMmb0/ix/eVWFKPVZjoEAoF2PU0+ZjWUpwjDsJXwiZvPTn/2KE//jy6xZt4Hc4H3IZjMoKQnDkCAICIKQMNx1BkH0exiGCCCbzZDep4lf3HQrq9e+Styxauw8DAJsSzJy5Ai079cdZfqtAUEQkMhlOfyw6ZgSID3V/pEFf+Oii68incsipayHudXcSymJkoKdO5orkaPazQghKBSKIOtPWGX/Vl9QdF3GjD6A8eMOJAhrGZ1SCtfz+cE116EsC1la8YEUPEI/4K67768kVkEY4vs+ybjD2lc3snjxMpKpFFqHHzwAQkhCP2Do0CEkE3GCIKwAoLUmZivWvboxUtlkcoDCR1qQzmW5/fd/4mc33kLcsUjFHdLJOBs2vs6cs75FV3c3llLUmzlbAyjAEYvFSu5oF3cov0Bbeweu65FMxNFmz9Q37JjDdy68kj/f9Vc+/rFptLa1seDxp2huaSWVShH2I1UeUBjcLekoWYJt25FfKIe3ARc8S1XpbIYlLyxn8aLFICXxdIpUKtXPOkE/TcAYg7AUba2t+GEt8ZFC4IeGSRPGMnLEMNwSJd5Th9aadCpFbp9BZBsbsJTqt/ADAiDmOGzavJXt23dgW6qGu/u+T2NDlquvuAivqwvP87Btq+4Q9X4glMOnGaB29RsAx3F45623eXbREqQwhKGuiQIFN+CMr57Kb277Jbl0mrbtOykWi7UgCBnlY+VTfPh1Vzmwarzg7nsfqCpk1obKgusz52tfZtniJ/jeDy5j0sTxhEEQXSsVxi2iW1uis601qgVK+aECYA0kNCVzWR5+aAFLlr3MJ6d/lO6Ch2WpGraYL3oMHzGcud+7lO07mlm14hWyTYMI2tqwxo4nPvN4ZGMD/ob1FBc+jHGLiFg8AqMq/TXG7F0AACghKAYBF11yFU88di+2ZfXKBoUQSAxLX1zBrbfdSaqhgaC9jcTnTyI39zpkNhe5eKXw/us0Wi88m3DHdoTjgDF0d+eJx2PYtk0YBHt8L2pA+hZqTSqb5vlFS/j6ORfi2AqlallfRFsFDzz4KG6+gBX4WAeOJzf3OoRto5t3otta0dvfxTl0OtnLr4EgqPiDjx8yDduyad+5E1PyL3sNAFEyEpJrauSO2//I6Wd8E1PKAIMgLBVAoutWr3kV4TiEhTzxY45H5howhTzYduQAHQfd3ELsE4djHTgO6Xvku7q57OLzWbroMc76+v8gjKGjvaPGzP7lAESJUUi2aRB3/P7PzDzuJJYue4lUwiERsytpbXc+jymhIRsaS5sfvR8vbBuZzUKpLLZjx04mjD+Qm395A88+9RCfPfYo2ne2oJTaI2F1j7ncMIw04fmlL3LUcScx56zzeWH5CpKJGJZS7DdiGAQBQkqCDeui3aDqxEVrUArd3kawbWukGVIybPgwtNZ0dBU4eNpUHn3wz1x66QV0tLaWCqZ7CQDlFDmTySCV4tZb72TGzBP5/ImncMcf7mbEiOEoISCVorDwEbzlLyCHDKmqANmoQTm677wV/e7bBEIyeJ8mDp52EAiB49jkix6uH/CjeVcz9/uX09nahpRqoK0koyRs1k6i4TAh5GejsriQ/efskZ9OpJIArFn7Kvfd+yArXlmDcuxoj8pzcRc9jTV0BGrkfmBbmI4OOn8xn67f/go7m6Nrxzucdvp/85VTv0DB9UtpcPRanh9wzNGfZttb77Dk+aUkksn6yuLGPBMU25+GUdLiAzrKkSCbi7bB/DIBAkQsTrhjOy3fPhNrzDhkNkuwbSv6nbdQ2RyF7jwfnf4Jrp17OUWvtspT3ifwg5Af/2guTz29iG1vvY0Ti2H6kRN84LSrXOqqcVhaIxwHkUwRbHod7+XlmPY2RK4BhCAMfCZNGIfrusQde7d7A54f0NiQ5bxzz8Trzkfm9a/yAUIIZL27PtHmPyIWQ6RSYFkQhugwJJFO88e77mPaITP4yQ2/wCklW9VqrpQi1IZTTp7N0JHDKXpev6LCgAFQpXS06LoEYVg/USkBUV0zMFqTzqYpeh4XX/hdLrliLnHHqgFACIHnBwwfti/TD/0Ybr7Qaz/ig0+GpKSjtQ1LWYwZdQCZVJKOltY9k/KGGiUl2cHD+OkNN/L3RUuJx+yaqk+5DnDQ1MlRiP0wNUBKSb6rizlzTmPposdYvGgBLyx+gquvvoTA9/cMCCai0SYIWPjEU1FfS42jiwQ+YP/9StTZfDjJkFKKzrZ2Tj31S/zmpvlRaAo02WyGa75/KbZt873vzyPb2DDggqjWBiEk7767vddmafljNpMGKftVeZP9rcg4sRgXfOccjDF05V201riuhx+EnP2NOex3wH54/XRMPR0sxtDY2NCrD6D8sau7u991R9mfFwqCgFxjjqFDBmOEwLJUZcc2NJDLZmjMZaNSmGUx0FYbozVHHP7J3WyXR0Jv2rI1iigfhg8wxqCUorsrT0tLG7LnqmiNZUnmnHEa2g9obWur9BAoFaXLZcGqzzLTU0pVrnVdj7Z33+T0Oacx63PHUPSC2m3yktdft3Y91LkpOiATUErR3dnJxtfe6BWfI5IS8u3zzuLJx//KcTOPxBhD+85mOlpa6WjvpDufx3XdqGXO83Bdj3y+QFdXNx1tbbTv2ElHewcjhw/lJzdcz69/NR/dQzhjDLalaG3v5KV/rMROxPtVHbaqu2fq6goyhgceepQvnjRrt2ZScH2OPvIIjj7yCFasWsOSJctY/tJKXt+8lbaWVjq6uirtM5aSJBMJMtkMQ4fsy/hxB/LJ6YfwmU8fTkMug+uHUYZSpeJhqIk7Fo88spDXN7xOdlBjPQ5X7KZBQnp97aDXYUgym+Xe+x7ikovOZ/KkcRSKXo16RvVAHyEF0w6azLSDJrOr68OnWPTQRlf2EhzbJhaPoaoe74eGfOm+1eYdmaHE83zm//wmLMeuS/2FMF6VCTxTrvC+2dcZAgNYliLf3c0FF1+J1qbUyal7NUrKkjZ0FzzyRY+CGyCkIpVKks1kyGYypFIpLNvG9wPyxV3XhrthlsYYwjAk7ljM/eH1vLhsOcl0uo/qX4axLOsz1d3T4bpSg6TqC6OINixzPL7gSc4577s4loXj2ARB0Gs1pJRYlio1TUVhbVd/QNQLoEteXKld1/b06uWNkFQixi9v/h3zfvRTMo25elRfGmMwyNVlPMsAiK6WzRsMrEWIPs/chEFAdlAjt9z0W2af/DV2bN9BKhEr9QKE77sqPaPAe4Ww8oqHYVRrTMRs5l03n/POv4R0Ol1P+NelHuk3mpL+qvJvqsoXBLFEw2Ah5FFRrapvRRFjDMl0mhUrVnHPfQ+STCSYNHEc6VQC21KEmtIKm5rO8Pe6V3SdLjFAgeNYOJbCthTPPb+Mr59zATffchupbKbU+NlnBEIhpDLG3Na8fcvD5f7I6lZZkxg0coQQ1mphyNQ7GKGUolgs4uULTJoyiS/85yxmzz6BKVMmEXd6t8WFPd5bit4PM8Cbb73Lc88t5g9/vJvHnngaz/XI5rL1UuyyVvu+FB/xdr6xvmevcKVdPtk46mIp5Y/7MytQJjT5fIGgUCCRSTNx4ngmTxzPoR//KGPHjmHIvoPJZTNkspkKkTHakM/n6ersoq2jk02bNrN23XpeXP4PVq9Zx9tvvQNAOpvpZ7eJ8YVQttF6Xnfrpit31y5f3Tdsko2jHpNSHtvfgYlKG0sQUigW0a4XcXXbIhGPE4/HSSQSCCkqql8sunhukYLrEbou6Oj6eDyO4zg1ZbZ+Cr+ku8k6ko0bg5LfM+81MkMmM3xQaDt/k0J+pASCRT9HZnbR3milw1KTU89eHiklQkZhs5IDGF3jO/o7MmOM3qCxji5NkdXMDb3n0FRqyJh9TaDvkKhjjQkBUx6aknuihPZ+FeWBlhFKlW1LCIUx4XOhUV8utr62tS9DUz3H5lR60OjLjDDfFchc7dic2Vtm5qpJTvXYXB5h5nc3J+fCGq+esTl6DhvGcvuPsSx5JkbMRjBR7KUDZKUF2mDgQYn5dVfL5rU95yDrHZ0tO8aSwR5iJ/fZORUjpmLE/sboGP/66UkhhHTBbDNCrCk0q5Ww0a2KbHpPvKP8NxyelntqeHo3GjFjLx2ifMbUu+L/D3YcnP3dcy/JAAAAAElFTkSuQmCC" alt="" width="64" height="64" />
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
