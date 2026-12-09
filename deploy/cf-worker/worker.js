const GITHUB_REPO = "Toevev/Sonora";
const LATEST_MANIFEST_URL = `https://github.com/${GITHUB_REPO}/releases/latest/download/latest.json`;
const DOWNLOAD_PATH_REGEX = /^\/sonora\/download\/(v\d+\.\d+\.\d+(?:[.-][0-9A-Za-z]+)*)\/([A-Za-z0-9._-]+\.(?:zip|json))$/;

export default {
  async fetch(request) {
    if (request.method !== "GET" && request.method !== "HEAD") {
      return new Response("Method Not Allowed", {
        status: 405,
        headers: {
          "Allow": "GET, HEAD",
          "Cache-Control": "no-store",
        },
      });
    }

    const url = new URL(request.url);
    const pathname = url.pathname;

    if (pathname.includes("..")) {
      return new Response("Not Found", { status: 404 });
    }

    let upstreamUrl = null;
    let cacheControl = "no-store";
    let forceJsonContentType = false;

    if (pathname === "/sonora/latest.json") {
      upstreamUrl = LATEST_MANIFEST_URL;
      cacheControl = "public, max-age=300";
      forceJsonContentType = true;
    } else {
      const match = pathname.match(DOWNLOAD_PATH_REGEX);
      if (match) {
        const tag = match[1];
        const filename = match[2];
        upstreamUrl = `https://github.com/${GITHUB_REPO}/releases/download/${encodeURIComponent(tag)}/${encodeURIComponent(filename)}`;
        cacheControl = "public, max-age=86400";
      }
    }

    if (!upstreamUrl) {
      return new Response("Not Found", {
        status: 404,
        headers: { "Cache-Control": "no-store" },
      });
    }

    const upstreamResponse = await fetch(upstreamUrl, {
      method: request.method,
      redirect: "follow",
      headers: {
        "User-Agent": "Sonora-Update-Proxy/1.0",
      },
    });

    const headers = new Headers();
    const contentType = forceJsonContentType && upstreamResponse.ok
      ? "application/json; charset=utf-8"
      : upstreamResponse.headers.get("content-type");
    if (contentType) {
      headers.set("Content-Type", contentType);
    }

    const contentLength = upstreamResponse.headers.get("content-length");
    if (contentLength) {
      headers.set("Content-Length", contentLength);
    }

    const etag = upstreamResponse.headers.get("etag");
    if (etag) {
      headers.set("ETag", etag);
    }

    const contentDisposition = upstreamResponse.headers.get("content-disposition");
    if (contentDisposition && !forceJsonContentType) {
      headers.set("Content-Disposition", contentDisposition);
    }

    headers.set("Cache-Control", upstreamResponse.ok ? cacheControl : "no-store");
    headers.set("X-Content-Type-Options", "nosniff");

    return new Response(request.method === "HEAD" ? null : upstreamResponse.body, {
      status: upstreamResponse.status,
      headers,
    });
  },
};
