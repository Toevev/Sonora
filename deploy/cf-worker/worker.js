const GITHUB_REPO = "Toevev/Sonora";
const OWN_ORIGIN = "https://update.samiko.top";
const MIRROR_PREFIXES = [
  "https://v4.gh-proxy.org/",
  "https://gh-proxy.org/",
];

const LATEST_MANIFEST_URL = `https://github.com/${GITHUB_REPO}/releases/latest/download/latest.json`;
const DOWNLOAD_PATH_REGEX = /^\/sonora\/download\/(v\d+\.\d+\.\d+(?:[.-][0-9A-Za-z]+)*)\/([A-Za-z0-9._-]+\.(?:zip|json))$/;

function buildAcceleratedDownloadUrls(version, assetName) {
  const normalizedVersion = String(version).trim().replace(/^v/i, "");
  const cleanAssetName = String(assetName).trim();
  const encodedTag = `v${encodeURIComponent(normalizedVersion)}`;
  const encodedAsset = encodeURIComponent(cleanAssetName);

  const githubDownloadUrl = `https://github.com/${GITHUB_REPO}/releases/download/${encodedTag}/${encodedAsset}`;
  const ownDownloadUrl = `${OWN_ORIGIN}/sonora/download/${encodedTag}/${encodedAsset}`;

  const urls = MIRROR_PREFIXES.map((prefix) => {
    const normalizedPrefix = prefix.endsWith("/") ? prefix : `${prefix}/`;
    return `${normalizedPrefix}${githubDownloadUrl}`;
  });
  urls.push(ownDownloadUrl);
  urls.push(githubDownloadUrl);
  return urls;
}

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

    if (pathname === "/sonora/latest.json") {
      const upstreamMethod = request.method === "HEAD" ? "GET" : request.method;
      const upstreamResponse = await fetch(LATEST_MANIFEST_URL, {
        method: upstreamMethod,
        redirect: "follow",
        headers: {
          "User-Agent": "Sonora-Update-Proxy/1.0",
        },
      });

      const headers = new Headers();
      headers.set("Content-Type", "application/json; charset=utf-8");
      headers.set("Cache-Control", upstreamResponse.ok ? "public, max-age=300" : "no-store");
      headers.set("X-Content-Type-Options", "nosniff");

      if (!upstreamResponse.ok) {
        return new Response(request.method === "HEAD" ? null : upstreamResponse.body, {
          status: upstreamResponse.status,
          headers,
        });
      }

      const rawText = await upstreamResponse.text();
      let responseBody = rawText;

      try {
        const data = JSON.parse(rawText);
        if (
          data
          && typeof data === "object"
          && !Array.isArray(data)
          && typeof data.version === "string"
          && data.version.trim().length > 0
          && typeof data.asset_name === "string"
          && data.asset_name.trim().length > 0
        ) {
          data.download_urls = buildAcceleratedDownloadUrls(data.version, data.asset_name);
          responseBody = `${JSON.stringify(data, null, 2)}\n`;
        }
      } catch {
        // 解析失败时原样透传上游文本
      }

      return new Response(request.method === "HEAD" ? null : responseBody, {
        status: 200,
        headers,
      });
    }

    const match = pathname.match(DOWNLOAD_PATH_REGEX);
    if (!match) {
      return new Response("Not Found", {
        status: 404,
        headers: { "Cache-Control": "no-store" },
      });
    }

    const tag = match[1];
    const filename = match[2];
    const upstreamUrl = `https://github.com/${GITHUB_REPO}/releases/download/${encodeURIComponent(tag)}/${encodeURIComponent(filename)}`;

    const upstreamResponse = await fetch(upstreamUrl, {
      method: request.method,
      redirect: "follow",
      headers: {
        "User-Agent": "Sonora-Update-Proxy/1.0",
      },
    });

    const headers = new Headers();
    const contentType = upstreamResponse.headers.get("content-type");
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
    if (contentDisposition) {
      headers.set("Content-Disposition", contentDisposition);
    }

    headers.set("Cache-Control", upstreamResponse.ok ? "public, max-age=86400" : "no-store");
    headers.set("X-Content-Type-Options", "nosniff");

    return new Response(request.method === "HEAD" ? null : upstreamResponse.body, {
      status: upstreamResponse.status,
      headers,
    });
  },
};
