// Command http is a sample worker for an API in PostgreSQL-only mode. It connects to the API's
// worker gateway over HTTP with an API key and needs no broker and no Redis.
//
//	FULOW_BASE_URL=https://fulow.example.com \
//	FULOW_API_KEY=<api key with WorkerGateway.Connect> \
//	FULOW_WORKER_ID=go-http-worker \
//	go run ./examples/http
package main

import (
	"context"
	"log"
	"os"
	"os/signal"
	"syscall"

	"github.com/Milvasoft/fulow/sdks/go/fulow"
)

func main() {
	options, err := fulow.OptionsFromEnv(fulow.Options{})

	if err != nil {
		log.Fatal(err)
	}

	if options.Transport == "" {
		options.Transport = "http"
	}

	if options.WorkerID == "" {
		options.WorkerID = "go-http-worker"
	}

	worker, err := fulow.NewWorker(options)

	if err != nil {
		log.Fatal(err)
	}

	err = worker.Handle("SdkHttpJob", func(_ context.Context, job *fulow.Job) (any, error) {
		job.Log("SdkHttpJob ran on the Go SDK over HTTP", nil)

		return map[string]any{"ok": true, "language": "go"}, nil
	})

	if err != nil {
		log.Fatal(err)
	}

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	if err := worker.Run(ctx); err != nil {
		log.Fatal(err)
	}
}
