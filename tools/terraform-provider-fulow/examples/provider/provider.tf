terraform {
  required_providers {
    fulow = {
      source = "milvasoft/fulow"
    }
  }
}

# url and api_key fall back to FULOW_URL and FULOW_API_KEY.
provider "fulow" {
  url = "https://fulow.example.com"
}
