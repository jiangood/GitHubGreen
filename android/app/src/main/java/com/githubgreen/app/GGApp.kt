package com.githubgreen.app

import android.app.Application

class GGApp : Application() {
    override fun onCreate() {
        super.onCreate()
        Engine.init(this)
        Engine.checkForUpdate()
    }
}
