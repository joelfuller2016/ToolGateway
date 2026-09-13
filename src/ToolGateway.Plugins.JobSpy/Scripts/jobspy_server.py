"""
Thin FastAPI wrapper around the JobSpy scrape_jobs function.
Provides HTTP endpoints for scraping, health, and site listing.
"""

import argparse
import time
import traceback

from fastapi import FastAPI
from pydantic import BaseModel
from typing import Optional
import uvicorn

app = FastAPI(title="JobSpy Daemon", version="1.0.0")

# ── Request / Response models ──────────────────────────────────

class ScrapeRequest(BaseModel):
    search_term: str
    location: Optional[str] = None
    site_name: Optional[str] = None  # csv: "indeed,linkedin,glassdoor"
    results_wanted: int = 20
    country: str = "USA"
    is_remote: Optional[bool] = None
    job_type: Optional[str] = None
    hours_old: Optional[int] = None
    proxy: Optional[str] = None
    offset: int = 0

# ── Startup state ──────────────────────────────────────────────

_proxy: Optional[str] = None
_jobspy_version: Optional[str] = None

# ── Endpoints ──────────────────────────────────────────────────

@app.post("/scrape")
def scrape(req: ScrapeRequest):
    from jobspy import scrape_jobs

    start = time.time()
    try:
        sites = [s.strip() for s in req.site_name.split(",")] if req.site_name else None
        kwargs = {
            "search_term": req.search_term,
            "results_wanted": req.results_wanted,
            "country_indeed": req.country,
            "offset": req.offset,
        }
        if sites:
            kwargs["site_name"] = sites
        if req.location:
            kwargs["location"] = req.location
        if req.is_remote is not None:
            kwargs["is_remote"] = req.is_remote
        if req.job_type:
            kwargs["job_type"] = req.job_type
        if req.hours_old is not None:
            kwargs["hours_old"] = req.hours_old

        proxy = req.proxy or _proxy
        if proxy:
            kwargs["proxy"] = proxy

        df = scrape_jobs(**kwargs)
        jobs = df.fillna("").to_dict(orient="records")
        for job in jobs:
            job["site_name"] = job.get("site_name") or job.get("site")
        elapsed = time.time() - start
        return {"jobs": jobs, "total_results": len(jobs), "error": None, "elapsed_seconds": round(elapsed, 2)}
    except Exception as exc:
        elapsed = time.time() - start
        return {"jobs": [], "total_results": 0, "error": f"{type(exc).__name__}: {exc}", "elapsed_seconds": round(elapsed, 2)}


@app.get("/sites")
def sites():
    return {"sites": ["indeed", "linkedin", "zip_recruiter", "glassdoor", "google", "bayt", "naukri", "workday"]}


@app.get("/health")
def health():
    return {"status": "ok", "version": _jobspy_version or "unknown"}


# ── Main ───────────────────────────────────────────────────────

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="JobSpy daemon server")
    parser.add_argument("--port", type=int, default=8765, help="Port to listen on")
    parser.add_argument("--proxy", type=str, default=None, help="Default proxy URL")
    args = parser.parse_args()

    _proxy = args.proxy

    try:
        from importlib.metadata import version as pkg_version
        _jobspy_version = pkg_version("python-jobspy")
    except Exception:
        _jobspy_version = "unknown"

    uvicorn.run(app, host="0.0.0.0", port=args.port, log_level="info")
