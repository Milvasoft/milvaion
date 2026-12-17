package provider

import (
	"context"
	"fmt"
	"os"
	"testing"
	"time"

	"github.com/hashicorp/terraform-plugin-testing/helper/resource"
	"github.com/hashicorp/terraform-plugin-testing/terraform"

	"github.com/Milvasoft/fulow/tools/fulow-cli/pkg/client"
)

// checkDestroyed verifies that every fulow_job in the state is gone from the server.
func checkDestroyed(url, key string) resource.TestCheckFunc {
	return func(s *terraform.State) error {
		c := client.New(url, key)
		for _, rs := range s.RootModule().Resources {
			if rs.Type != "fulow_job" {
				continue
			}
			if _, err := c.GetJob(context.Background(), rs.Primary.ID); !client.IsNotFound(err) {
				return fmt.Errorf("job %s still exists after destroy (err=%v)", rs.Primary.ID, err)
			}
		}
		return nil
	}
}

// Acceptance tests run against a real Fulow. They are skipped unless TF_ACC
// is set, and need:
//
//	FULOW_ACC_URL             e.g. http://localhost:5000
//	FULOW_ACC_API_KEY         a key with ScheduledJobManagement.* and WorkerManagement.List/Detail
//	FULOW_ACC_WORKER_ID       an active worker, e.g. sample-worker from docker-compose
//	FULOW_ACC_JOB_NAME        a job type that worker offers, e.g. TestJob
//
// They create and delete jobs whose names start with "tf-acc-".

func accEnv(t *testing.T) (url, key, worker, jobName string) {
	t.Helper()
	if os.Getenv("TF_ACC") == "" {
		t.Skip("set TF_ACC=1 to run acceptance tests against a real Fulow")
	}
	requireTerraform(t)
	url, key = os.Getenv("FULOW_ACC_URL"), os.Getenv("FULOW_ACC_API_KEY")
	worker, jobName = os.Getenv("FULOW_ACC_WORKER_ID"), os.Getenv("FULOW_ACC_JOB_NAME")
	if url == "" || key == "" || worker == "" || jobName == "" {
		t.Fatal("acceptance tests need FULOW_ACC_URL, FULOW_ACC_API_KEY, FULOW_ACC_WORKER_ID and FULOW_ACC_JOB_NAME")
	}
	return
}

func TestAccJob(t *testing.T) {
	url, key, worker, jobName := accEnv(t)
	name := fmt.Sprintf("tf-acc-%d", time.Now().UnixNano())
	provider := fmt.Sprintf("provider \"fulow\" {\n  url = %q\n  api_key = %q\n}\n", url, key)

	resource.Test(t, resource.TestCase{
		ProtoV6ProviderFactories: protoV6Factories,
		Steps: []resource.TestStep{
			{
				Config: provider + fmt.Sprintf(`
data "fulow_worker" "w" {
  worker_id = %[2]q
}

resource "fulow_job" "test" {
  name            = %[1]q
  description     = "created by the acceptance tests"
  tags            = ["tf-acc"]
  worker_id       = data.fulow_worker.w.worker_id
  job_name        = %[3]q
  cron_expression = "0 0 3 * * *"
  is_active       = false
  job_data        = jsonencode({ source = "terraform" })
  auto_disable = {
    threshold              = 4
    failure_window_minutes = 30
  }
}

data "fulow_job" "lookup" {
  name       = fulow_job.test.name
  depends_on = [fulow_job.test]
}
`, name, worker, jobName),
				Check: resource.ComposeAggregateTestCheckFunc(
					resource.TestCheckResourceAttrSet("fulow_job.test", "id"),
					resource.TestCheckResourceAttr("data.fulow_worker.w", "status", "Active"),
					resource.TestCheckTypeSetElemAttr("data.fulow_worker.w", "job_names.*", jobName),
					resource.TestCheckResourceAttrPair("data.fulow_job.lookup", "id", "fulow_job.test", "id"),
					resource.TestCheckResourceAttr("data.fulow_job.lookup", "auto_disable.threshold", "4"),
					resource.TestCheckResourceAttr("data.fulow_job.lookup", "job_data", `{"source":"terraform"}`),
				),
			},
			{
				Config: provider + fmt.Sprintf(`
resource "fulow_job" "test" {
  name                        = %[1]q
  tags                        = ["tf-acc", "updated"]
  worker_id                   = %[2]q
  job_name                    = %[3]q
  cron_expression             = "0 30 3 * * *"
  is_active                   = false
  concurrent_execution_policy = "Queue"
  execution_timeout_seconds   = 120
  job_data                    = jsonencode({ source = "terraform", step = 2 })
}
`, name, worker, jobName),
				Check: resource.ComposeAggregateTestCheckFunc(
					resource.TestCheckResourceAttr("fulow_job.test", "concurrent_execution_policy", "Queue"),
					resource.TestCheckResourceAttr("fulow_job.test", "tags.#", "2"),
				),
			},
			{
				ResourceName:            "fulow_job.test",
				ImportState:             true,
				ImportStateVerify:       true,
				ImportStateVerifyIgnore: []string{"auto_disable"},
			},
		},
		CheckDestroy: checkDestroyed(url, key),
	})
}

func TestAccOneTimeJob(t *testing.T) {
	url, key, worker, jobName := accEnv(t)
	name := fmt.Sprintf("tf-acc-once-%d", time.Now().UnixNano())
	at := time.Now().Add(240 * time.Hour).UTC().Truncate(time.Second).Format(time.RFC3339)
	resource.Test(t, resource.TestCase{
		ProtoV6ProviderFactories: protoV6Factories,
		Steps: []resource.TestStep{
			{
				Config: fmt.Sprintf(`
provider "fulow" {
  url     = %q
  api_key = %q
}
resource "fulow_job" "once" {
  name       = %q
  worker_id  = %q
  job_name   = %q
  execute_at = %q
  is_active  = false
}
`, url, key, name, worker, jobName, at),
				Check: resource.TestCheckResourceAttr("fulow_job.once", "execute_at", at),
			},
			{
				ResourceName:            "fulow_job.once",
				ImportState:             true,
				ImportStateVerify:       true,
				ImportStateVerifyIgnore: []string{"auto_disable"},
			},
		},
		CheckDestroy: checkDestroyed(url, key),
	})
}
