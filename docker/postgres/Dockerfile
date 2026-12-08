# pgvector eklentili PostgreSQL imajı.
FROM postgres:17-alpine AS extension
RUN apk add --no-cache build-base curl \
    && mkdir /src && curl -fsSL --retry 3 https://codeload.github.com/pgvector/pgvector/tar.gz/refs/tags/v0.8.1 | tar xz -C /src --strip-components=1 \
    && make -C /src OPTFLAGS="" with_llvm=no \
    && make -C /src with_llvm=no DESTDIR=/extension install
FROM postgres:17-alpine
COPY --from=extension /extension/ /
