"""Validates the JWT issued by the ASP.NET Core API (shared HS256 secret)."""
import base64
import hashlib
import hmac
from dataclasses import dataclass
from uuid import UUID

import jwt
from fastapi import Depends, HTTPException, Request, status
from fastapi.security import HTTPAuthorizationCredentials, HTTPBearer

from .config import Settings, get_settings

_bearer = HTTPBearer(auto_error=False)

# Token binding (backend Infrastructure/TokenBinding.cs, keep in step): the token's signed "bnd" claim is the
# fingerprint of an HttpOnly cookie that only the browser that signed in has. The API forwards the cookie's value.
BINDING_COOKIE = "erp_bind"
BINDING_HEADER = "x-token-binding"


@dataclass(frozen=True)
class Principal:
    user_id: UUID
    org_id: UUID
    role: str
    session_id: UUID  # "sid": the login session; checked against the DB per request (see SessionGuard)


def _binding_matches(claim: object, presented: str | None) -> bool:
    if claim is None:  # issued unbound, to a desktop app too old to send it; the claim can't be stripped (signed)
        return True
    digest = hashlib.sha256((presented or "").encode()).digest()
    fingerprint = base64.urlsafe_b64encode(digest).rstrip(b"=")
    return bool(presented) and hmac.compare_digest(str(claim).encode(), fingerprint)


def decode_token(token: str, s: Settings, binding: str | None = None) -> Principal:
    """`binding` is the caller's binding value; a bound token without its own one was copied and is refused."""
    try:
        claims = jwt.decode(
            token,
            s.jwt_secret,
            algorithms=["HS256"],
            audience=s.jwt_audience,
            issuer=s.jwt_issuer,
            options={"require": ["exp", "sub", "org_id", "sid"]},
        )
        if not _binding_matches(claims.get("bnd"), binding):
            raise HTTPException(status.HTTP_401_UNAUTHORIZED, "The token was issued to another browser")
        return Principal(UUID(claims["sub"]), UUID(claims["org_id"]), claims.get("role", "User"),
                         UUID(claims["sid"]))
    except (jwt.PyJWTError, ValueError, KeyError) as e:
        raise HTTPException(status.HTTP_401_UNAUTHORIZED, "Invalid or expired token") from e


def current_principal(
    request: Request,
    creds: HTTPAuthorizationCredentials | None = Depends(_bearer),
    s: Settings = Depends(get_settings),
) -> Principal:
    if creds is None or creds.scheme.lower() != "bearer":
        raise HTTPException(status.HTTP_401_UNAUTHORIZED, "Missing bearer token")
    return decode_token(creds.credentials, s,
                        request.headers.get(BINDING_HEADER) or request.cookies.get(BINDING_COOKIE))
