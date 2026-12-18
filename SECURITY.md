# Security

If you find a security problem in SnatchIt, please report it privately through
**[GitHub's private vulnerability reporting](https://github.com/tylertbo-oss/snatchit/security/advisories/new)**
rather than in a public issue. You'll get a reply as soon as possible, and a fix will go out as a new release,
which everyone's SnatchIt offers automatically.

Only the newest release gets fixes.

What SnatchIt does with data: captures and settings stay on your PC. The only network request is the optional
once-a-day update check, which asks GitHub for the newest release and sends nothing about you.

Installers are built from this repository by GitHub Actions; each release lists SHA-256 checksums in `SHA256SUMS.txt`.
