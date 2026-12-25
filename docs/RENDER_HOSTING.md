# Free hosting on Render

The branch `integration/all-features` has every group member's features and the
files Render needs (`Dockerfile`, `.dockerignore`, hosted demo mode in `Program.cs`).

## 1. Push the branch (from the asmasifislam account)

```powershell
git push https://asmasifislam@github.com/moureenislam/BikriBoost.git integration/all-features
```

This adds a new branch only. It does not change `main`.

## 2. Create the Render service

1. Sign up at https://render.com (free; signing in with GitHub is easiest).
2. **New → Web Service → Public Git Repository**, URL `https://github.com/moureenislam/BikriBoost`.
3. Branch: `integration/all-features`. Runtime: **Docker** (detected from the Dockerfile).
4. Plan: **Free**. Click **Deploy**. The first build takes about 5–10 minutes.
5. Share the `https://<name>.onrender.com` link.

If the build fails, copy the error from Render's log.

## How the free link behaves

- It sleeps after 15 minutes without visitors; the next visit takes about a minute to wake it.
  Open it a minute before presenting.
- Each restart rebuilds fresh demo data. Anything visitors added is lost.
- Sign in with `owner@demo.bikriboost.test` / `Demo@12345`. The login is public, so never enter real customer data.

## Local demo

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Start-Demo.ps1 -DatabaseFile showcase-all-features.db
```

Then open http://localhost:5071/.
