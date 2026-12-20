"""ToolGateway Service Discovery Client for Python apps.

Drop this file into any Python project. On startup, it discovers services
from ToolGateway and provides both proxy URLs and direct URLs.

Usage:
    from toolgateway import gateway

    # Lookup by service type (recommended)
    flaresolverr = gateway.lookup("flaresolverr")
    print(flaresolverr.proxy_url)   # http://localhost:5234/proxy/flaresolverr
    print(flaresolverr.direct_url)  # http://localhost:8191

    # Lookup by tag
    scrapers = gateway.find_by_tag("scraping")

    # Get all services
    all_services = gateway.discover()

    # Use with fallback (tries discovery, falls back to direct URL)
    url = gateway.get_url("flaresolverr", fallback="http://localhost:8191")

    # A gateway that requires credentials: pass a gateway API key (tgk_...) with the gateway.admin
    # scope, which discovery needs, or set TOOLGATEWAY_API_KEY. It is sent as X-API-Key; without
    # one, requests are sent as before.
    keyed = GatewayClient(api_key="tgk_...")
"""

import os
import logging
from dataclasses import dataclass, field
from typing import Optional

import requests

logger = logging.getLogger(__name__)

GATEWAY_URL = os.environ.get("TOOLGATEWAY_URL", "http://localhost:5234")
USE_PROXY = os.environ.get("TOOLGATEWAY_USE_PROXY", "true").lower() == "true"


@dataclass
class Service:
    name: str
    proxy_url: str
    direct_url: str
    healthy: bool = False
    description: str = ""
    tags: list = field(default_factory=list)
    service_type: str = ""

    @property
    def url(self) -> str:
        """Returns proxy URL if USE_PROXY is true, otherwise direct URL."""
        return self.proxy_url if USE_PROXY else self.direct_url


class GatewayClient:
    def __init__(self, gateway_url: str = GATEWAY_URL, timeout: int = 3, api_key: Optional[str] = None):
        """Create a client.

        Args:
            gateway_url: Gateway address (default: TOOLGATEWAY_URL, then http://localhost:5234).
            timeout: Request timeout in seconds.
            api_key: Optional gateway API key (tgk_...) with the gateway.admin scope, which discovery needs;
                sent as X-API-Key (default: TOOLGATEWAY_API_KEY). Needed when the gateway does not trust local
                callers or the client runs on another machine.
        """
        self.gateway_url = gateway_url.rstrip("/")
        self.timeout = timeout
        key = (api_key if api_key is not None else os.environ.get("TOOLGATEWAY_API_KEY", "")).strip()
        self._headers = {"X-API-Key": key} if key else {}
        self._cache: dict[str, Service] = {}

    def discover(self, tag: str = None, service_type: str = None) -> list[Service]:
        """Discover all services, optionally filtered by tag or type."""
        try:
            params = {}
            if tag:
                params["tag"] = tag
            if service_type:
                params["type"] = service_type

            resp = requests.get(
                f"{self.gateway_url}/api/discovery",
                params=params,
                headers=self._headers,
                timeout=self.timeout,
            )
            resp.raise_for_status()
            data = resp.json()

            services = []
            for api in data.get("apis", []):
                svc = Service(
                    name=api["name"],
                    proxy_url=api["proxyUrl"],
                    direct_url=api["directUrl"],
                    healthy=api.get("healthy", False),
                    description=api.get("description", ""),
                    tags=api.get("tags", []),
                    service_type=api.get("serviceType", ""),
                )
                self._cache[svc.name] = svc
                if svc.service_type:
                    self._cache[f"type:{svc.service_type}"] = svc
                services.append(svc)

            return services
        except Exception as e:
            logger.warning(f"ToolGateway discovery failed: {e}")
            return []

    def lookup(self, service_type: str) -> Optional[Service]:
        """Lookup a single service by its type (e.g., 'flaresolverr', 'ai-router')."""
        # Check cache first
        cached = self._cache.get(f"type:{service_type}")
        if cached:
            return cached

        try:
            resp = requests.get(
                f"{self.gateway_url}/api/discovery/lookup/{service_type}",
                headers=self._headers,
                timeout=self.timeout,
            )
            if resp.status_code == 404:
                return None
            resp.raise_for_status()
            api = resp.json()

            svc = Service(
                name=api["name"],
                proxy_url=api["proxyUrl"],
                direct_url=api["directUrl"],
                description=api.get("description", ""),
                tags=api.get("tags", []),
                service_type=api.get("serviceType", ""),
                healthy=True,
            )
            self._cache[svc.name] = svc
            self._cache[f"type:{service_type}"] = svc
            return svc
        except Exception as e:
            logger.warning(f"ToolGateway lookup failed for '{service_type}': {e}")
            return None

    def find_by_tag(self, tag: str) -> list[Service]:
        """Find all services with a specific tag."""
        return self.discover(tag=tag)

    def get_url(self, service_type: str, fallback: str = None, use_proxy: bool = None) -> str:
        """Get a service URL with fallback. Best for config values.

        Args:
            service_type: The service type to look up.
            fallback: Direct URL to use if discovery fails.
            use_proxy: Override USE_PROXY for this call.

        Returns:
            The service URL (proxy or direct based on settings).
        """
        svc = self.lookup(service_type)
        if svc:
            if use_proxy is not None:
                return svc.proxy_url if use_proxy else svc.direct_url
            return svc.url

        if fallback:
            logger.info(f"Using fallback URL for '{service_type}': {fallback}")
            return fallback

        raise ValueError(
            f"Service '{service_type}' not found and no fallback provided. "
            f"Is ToolGateway running at {self.gateway_url}?"
        )


# Global instance — import and use directly
gateway = GatewayClient()
