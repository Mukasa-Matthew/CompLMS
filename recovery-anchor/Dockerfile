FROM python:3.13-slim
WORKDIR /app
COPY anchor.py /app/anchor.py
RUN mkdir -p /state && chown 65532:65532 /state
USER 65532:65532
ENTRYPOINT ["python", "/app/anchor.py"]
