# 4. Access tokens tied to sessions

**Status:** accepted

## Context

A signed token (JWT) can be checked without the database, but it can't be cancelled before it expires. In a
bank, logging out or losing a phone has to take effect immediately.

## Decision

- Access tokens last 10 minutes and name a session. Each request checks that the session is still active.
- Refresh tokens are 256 random bits, stored as a hash, and work once. Using one twice ends the session.
- Changing a password or a role ends all of that user's sessions.
- Logging in, changing a password and changing roles lock the user's row, so a login already in
  progress can't slip past a password change.

## Consequences

- One small indexed read per request. In return, logout is immediate.
- An app that sends the same refresh token twice by accident has to log in again.
- Because the database is read anyway, a plain random session token would also work. JWTs were kept
  because the framework and API tools support them directly.
